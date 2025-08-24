using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Interfaces;
using AskYourDocs.Presentation.Settings;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;

namespace AskYourDocs.Presentation.Services;

public class ChatService : IChatService
{
    private readonly IHttpClientFactory _factory;
    private readonly ElasticsearchSettings _es;
    private readonly OllamaSettings _ol;

    private const double ScoreThreshold = 8.0;  
    private const int NumCandidates = 200;   

    public ChatService(IHttpClientFactory factory, IOptions<ElasticsearchSettings> es, IOptions<OllamaSettings> ol)
    {
        _factory = factory;
        _es = es.Value;
        _ol = ol.Value;
    }

    public async Task<ChatResponseDto> AskAsync(string question, int topK = 5)
    {
        var es = _factory.CreateClient("es");
        var ol = _factory.CreateClient("ollama");

        var embReq = new { model = _ol.EmbedModel, prompt = question };
        var embRes = await ol.PostAsync("/api/embeddings",
            new StringContent(JsonSerializer.Serialize(embReq), Encoding.UTF8, "application/json"));
        embRes.EnsureSuccessStatusCode();

        using var s1 = await embRes.Content.ReadAsStreamAsync();
        using var j1 = await JsonDocument.ParseAsync(s1);
        var vector = j1.RootElement.GetProperty("embedding")
                                   .EnumerateArray()
                                   .Select(e => e.GetSingle())
                                   .ToArray();

        var searchBody = new
        {
            size = topK * 3,
            min_score = 7.0, 
            query = new
            {
                @bool = new
                {
                    should = new object[]
                    {
                            new {
                                multi_match = new {
                                    query = question,
                                    fields = new[] { "text^2", "title^3" },
                                    type = "best_fields",
                                    tie_breaker = 0.3,
                                    boost = 2.0 
                                }
                            }
                    },
                    must = new object[]
                    {
                            new {
                                knn = new
                                {
                                    field = "embedding",
                                    query_vector = vector,
                                    k = topK * 2,
                                    num_candidates = NumCandidates,
                                    boost = 0.5
                                }
                            }
                    }
                }
            },
            _source = new[] { "title", "text", "doc_id", "chunk_id" }
        };

        var searchRes = await es.PostAsync($"/{_es.Index}/_search",
            new StringContent(JsonSerializer.Serialize(searchBody), Encoding.UTF8, "application/json"));
        searchRes.EnsureSuccessStatusCode();

        using var s2 = await searchRes.Content.ReadAsStreamAsync();
        using var j2 = await JsonDocument.ParseAsync(s2);
        var rawHits = j2.RootElement.GetProperty("hits").GetProperty("hits")
            .EnumerateArray()
            .ToList();

        var uniqueHits = rawHits
            .GroupBy(h => {
                var src = h.GetProperty("_source");
                return src.GetProperty("doc_id").GetString();
            })
            .Select(g => g.OrderByDescending(h => h.GetProperty("_score").GetSingle()).First())
            .OrderByDescending(h => h.GetProperty("_score").GetSingle())
            .Take(topK)
            .ToList();

        if (!uniqueHits.Any())
        {
            return new ChatResponseDto
            {
                Question = question,
                Answer = "I don't have enough relevant information in the documents to answer this question.",
                Citations = new List<ChatResponseDto.Citation>()
            };
        }

        var contextItems = uniqueHits
            .Select((h, idx) => {
                var src = h.GetProperty("_source");
                var text = src.GetProperty("text").GetString() ?? "";
                var docId = src.GetProperty("doc_id").GetString() ?? "";
                var title = src.GetProperty("title").GetString() ?? "";
                var score = h.GetProperty("_score").GetSingle();
                return new { text, docId, title, score, index = idx };
            })
            .ToList();

        var relevantContextItems = contextItems
            .Where(c => IsRelevantToQuestion(c.text, question))
            .ToList();

        if (!relevantContextItems.Any() && contextItems.Any())
        {
            relevantContextItems = contextItems.Take(2).ToList(); 
        }

        var contexts = relevantContextItems.Select(c => c.text).ToList();

        var chatReq = new
        {
            model = _ol.ChatModel,
            prompt = $"You are a helpful assistant. Answer the question using ONLY the provided context. " +
                     $"If the context doesn't contain relevant information, say you don't know.\n\n" +
                     $"Context:\n{string.Join("\n\n---\n\n", contexts)}\n\n" +
                     $"Question: {question}\n\n" +
                     $"Answer concisely and cite which context passages you used:",
            stream = false,
            options = new
            {
                temperature = 0.1, 
                top_p = 0.9
            }
        };

        var chatRes = await ol.PostAsync("/api/generate",
            new StringContent(JsonSerializer.Serialize(chatReq), Encoding.UTF8, "application/json"));
        chatRes.EnsureSuccessStatusCode();

        using var s3 = await chatRes.Content.ReadAsStreamAsync();
        using var j3 = await JsonDocument.ParseAsync(s3);
        var answer = j3.RootElement.TryGetProperty("response", out var resp) ? resp.GetString() ?? "" : "";

        var citations = contextItems
            .Where(c => c.score > ScoreThreshold && IsRelevantToQuestion(c.text, question))
            .Select(c => new ChatResponseDto.Citation
            {
                DocId = c.docId,
                Title = c.title,
                Snippet = c.text.Length > 200 ? c.text.Substring(0, 200) + "..." : c.text
            })
            .ToList();

        return new ChatResponseDto
        {
            Question = question,
            Answer = answer,
            Citations = citations
        };
    }

    private bool IsRelevantToQuestion(string documentText, string question)
    {
        var stopWords = new HashSet<string> { "the", "is", "at", "which", "on", "a", "an", "and", "or", "but", "in", "with", "to", "for", "of", "as", "by", "that", "this", "it", "from", "be", "are", "was", "were", "been" };

        var questionKeywords = question.ToLower()
            .Split(new[] { ' ', '?', '.', ',', '!', ';', ':', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2 && !stopWords.Contains(w))
            .ToHashSet();

        var docLower = documentText.ToLower();
        var docWords = docLower
            .Split(new[] { ' ', '?', '.', ',', '!', ';', ':', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2)
            .ToList();

        var exactMatches = docWords.Count(w => questionKeywords.Contains(w));

        var partialMatches = questionKeywords.Count(keyword =>
            docWords.Any(docWord => docWord.Contains(keyword) || keyword.Contains(docWord)));

        var domainTerms = new[] { "tcp", "ip", "tcp/ip", "protocol", "internet", "network", "arpanet" };
        var hasDomainTerm = domainTerms.Any(term => docLower.Contains(term)) &&
                           domainTerms.Any(term => question.ToLower().Contains(term));
        return exactMatches >= 2 || partialMatches >= 3 || (hasDomainTerm && (exactMatches >= 1 || partialMatches >= 2));
    }
}


