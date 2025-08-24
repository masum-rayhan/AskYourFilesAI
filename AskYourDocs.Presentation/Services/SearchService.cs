using AskYourDocs.Presentation.Interfaces;
using AskYourDocs.Presentation.Settings;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AskYourDocs.Presentation.Services;

public class SearchService(
    IHttpClientFactory factory,
    IOptions<ElasticsearchSettings> es,
    IOptions<OllamaSettings> ol,
    ILogger<SearchService> logger) : ISearchService
{
    private readonly IHttpClientFactory _factory = factory;
    private readonly ElasticsearchSettings _es = es.Value;
    private readonly OllamaSettings _ol = ol.Value;
    private readonly ILogger<SearchService> _logger = logger;

    private const int TopChunksPerDoc = 1;

    public async Task<string> SearchBaselineAsync(string q, int from = 0, int size = 10)
    {
        var es = _factory.CreateClient("es");

        var body = new
        {
            from,
            size,
            query = new
            {
                @bool = new
                {
                    should = new object[]
                    {
                        new
                        {
                            multi_match = new
                            {
                                query = q,
                                fields = new[] { "title^5", "text^3" },
                                type = "best_fields",
                                @operator = "and",
                                tie_breaker = 0.3
                            }
                        },
                        new
                        {
                            match_phrase = new
                            {
                                text = new { query = q, slop = 2, boost = 2.0 }
                            }
                        },
                        new
                        {
                            match_phrase = new
                            {
                                title = new { query = q, slop = 1, boost = 3.0 }
                            }
                        }
                    },
                    minimum_should_match = 1
                }
            },
            _source = new[] { "title", "text", "doc_id", "chunk_id" },
            highlight = new
            {
                fields = new
                {
                    text = new
                    {
                        fragment_size = 150,
                        number_of_fragments = 1,
                        pre_tags = new[] { "<em>" },
                        post_tags = new[] { "</em>" }
                    },
                    title = new
                    {
                        number_of_fragments = 0,
                        pre_tags = new[] { "<em>" },
                        post_tags = new[] { "</em>" }
                    }
                }
            }
        };

        var res = await es.PostAsync($"/{_es.Index}/_search",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadAsStringAsync();

        _logger.LogInformation($"Raw ES response for query '{q}': {json}");

        return await FilterAndDeduplicateResults(json, size, q);
    }

    public async Task<string> SearchHybridAsync(string query, int from = 0, int size = 10)
    {
        var es = _factory.CreateClient("es");
        var ol = _factory.CreateClient("ollama");

        var embReq = new { model = _ol.EmbedModel, prompt = query };
        var embRes = await ol.PostAsync("/api/embeddings",
            new StringContent(JsonSerializer.Serialize(embReq), Encoding.UTF8, "application/json"));
        embRes.EnsureSuccessStatusCode();

        using var s = await embRes.Content.ReadAsStreamAsync();
        using var j = await JsonDocument.ParseAsync(s);

        if (!j.RootElement.TryGetProperty("embedding", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new Exception("No embedding returned.");
        var vector = arr.EnumerateArray().Select(e => e.GetSingle()).ToArray();

        var body = new
        {
            from,
            size,
            query = new
            {
                @bool = new
                {
                    should = new object[]
                    {
                        new
                        {
                            multi_match = new
                            {
                                query = query,
                                fields = new[] { "title^5", "text^3" },
                                type = "best_fields",
                                @operator = "and",
                                tie_breaker = 0.3,
                                boost = 2.0
                            }
                        },
                        new
                        {
                            match_phrase = new
                            {
                                text = new { query = query, slop = 2, boost = 2.5 }
                            }
                        },
                        new
                        {
                            knn = new
                            {
                                field = "embedding",
                                query_vector = vector,
                                k = Math.Max(size * 2, 50),
                                num_candidates = 1000,
                                boost = 1.0
                            }
                        }
                    },
                    minimum_should_match = 1
                }
            },
            _source = new[] { "title", "text", "doc_id", "chunk_id" },
            highlight = new
            {
                fields = new
                {
                    text = new
                    {
                        fragment_size = 150,
                        number_of_fragments = 1,
                        pre_tags = new[] { "<em>" },
                        post_tags = new[] { "</em>" }
                    },
                    title = new
                    {
                        number_of_fragments = 0,
                        pre_tags = new[] { "<em>" },
                        post_tags = new[] { "</em>" }
                    }
                }
            },
            rescore = new
            {
                window_size = Math.Max(size * 5, 50),
                query = new
                {
                    rescore_query = new
                    {
                        @bool = new
                        {
                            should = new object[]
                            {
                                new
                                {
                                    match_phrase = new
                                    {
                                        text = new { query = query, slop = 3, boost = 2.0 }
                                    }
                                },
                                new
                                {
                                    match_phrase = new
                                    {
                                        title = new { query = query, slop = 1, boost = 2.0 }
                                    }
                                }
                            }
                        }
                    },
                    query_weight = 0.7,
                    rescore_query_weight = 1.5
                }
            }
        };

        var res = await es.PostAsync($"/{_es.Index}/_search",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadAsStringAsync();

        _logger.LogInformation($"Raw ES response for hybrid query '{query}': {json}");

        return await FilterAndDeduplicateResults(json, size, query);
    }

    private async Task<string> FilterAndDeduplicateResults(string json, int size, string originalQuery)
    {
        using var resultStream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        using var resultDoc = await JsonDocument.ParseAsync(resultStream);

        var hits = resultDoc.RootElement
            .GetProperty("hits")
            .GetProperty("hits")
            .EnumerateArray()
            .ToList();

        _logger.LogDebug("Initial hits count: {Count} for query: '{Query}'", hits.Count, originalQuery);

        var deduped = hits
            .GroupBy(h => h.GetProperty("_source").GetProperty("doc_id").GetString() ?? "")
            .SelectMany(g => g
                .OrderByDescending(h => h.GetProperty("_score").GetSingle())
                .Take(TopChunksPerDoc))
            .OrderByDescending(h => h.GetProperty("_score").GetSingle())
            .Take(size)
            .ToList();

        _logger.LogInformation("Final results after dedupe: {Count} (requested size {Size})", deduped.Count, size);

        var filteredResponse = new
        {
            took = resultDoc.RootElement.GetProperty("took").GetInt32(),
            timed_out = resultDoc.RootElement.GetProperty("timed_out").GetBoolean(),
            _shards = resultDoc.RootElement.GetProperty("_shards"),
            hits = new
            {
                total = new
                {
                    value = deduped.Count,
                    relation = "eq"
                },
                max_score = deduped.Any() ? deduped.Max(h => h.GetProperty("_score").GetSingle()) : 0,
                hits = deduped
            }
        };

        return JsonSerializer.Serialize(filteredResponse, new JsonSerializerOptions
        {
            WriteIndented = true
        });
    }
    private HashSet<string> ExtractKeywords(string text, HashSet<string> stopWords)
    {
        var cleaned = Regex.Replace(text.ToLower(), @"[^\w\s-]", " ");
        var words = cleaned.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

        return words
            .Where(w => w.Length > 2 && !stopWords.Contains(w) && !Regex.IsMatch(w, @"^\d+$"))
            .ToHashSet();
    }
    private double CalculateNgramScore(string text, string query, int ngramSize = 3)
    {
        var textLower = text.ToLower();
        var queryLower = query.ToLower();

        if (queryLower.Length < ngramSize) return 0;

        var queryNgrams = new HashSet<string>();
        for (int i = 0; i <= queryLower.Length - ngramSize; i++)
        {
            queryNgrams.Add(queryLower.Substring(i, ngramSize));
        }

        var matchCount = 0;
        foreach (var ngram in queryNgrams)
        {
            if (textLower.Contains(ngram))
            {
                matchCount++;
            }
        }

        return queryNgrams.Count > 0 ? (double)matchCount / queryNgrams.Count : 0;
    }
}