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

    public async Task<string> SearchBaselineAsync(string q, int from = 0, int size = 10)
    {
        var es = _factory.CreateClient("es");

        // Very simple query that should definitely match AI content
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
                    // Simple match query for all terms
                    new
                    {
                        match = new
                        {
                            text = new
                            {
                                query = q,
                                @operator = "or" // Match ANY of the terms
                            }
                        }
                    },
                    // Also search in title
                    new
                    {
                        match = new
                        {
                            title = new
                            {
                                query = q,
                                @operator = "or"
                            }
                        }
                    }
                    }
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
                    }
                }
            }
        };

        var res = await es.PostAsync($"/{_es.Index}/_search",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        var json = await res.Content.ReadAsStringAsync();

        // Log the raw response to see what Elasticsearch is returning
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
            size = size * 3,
            min_score = 10.0,
            query = new
            {
                @bool = new
                {
                    should = new object[]
                    {
                        new
                        {
                            match_phrase = new
                            {
                                text = new
                                {
                                    query = query,
                                    boost = 5.0,
                                    slop = 2
                                }
                            }
                        },
                        new
                        {
                            multi_match = new
                            {
                                query = query,
                                fields = new[] { "text^3", "title^5" },
                                type = "best_fields",
                                tie_breaker = 0.3,
                                boost = 3.0
                            }
                        },
                        new
                        {
                            knn = new
                            {
                                field = "embedding",
                                query_vector = vector,
                                k = 10,
                                num_candidates = 100, 
                                boost = 0.1 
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
                    }
                }
            },
            rescore = new
            {
                window_size = 50,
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
                                        text = new
                                        {
                                            query = query,
                                            slop = 3
                                        }
                                    }
                                },
                                new
                                {
                                    match_phrase = new
                                    {
                                        title = new
                                        {
                                            query = query,
                                            boost = 2.0
                                        }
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
        var json = await res.Content.ReadAsStringAsync();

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

        _logger.LogDebug($"Initial hits count: {hits.Count} for query: '{originalQuery}'");

        // Log each hit before filtering
        foreach (var hit in hits)
        {
            var source = hit.GetProperty("_source");
            var score = hit.GetProperty("_score").GetSingle();
            var docId = source.GetProperty("doc_id").GetString();
            var text = source.GetProperty("text").GetString() ?? "";

            _logger.LogDebug($"Hit: DocId={docId}, Score={score}, Text preview: {text.Substring(0, Math.Min(100, text.Length))}...");
        }

        var deduped = hits
            .GroupBy(h =>
            {
                var src = h.GetProperty("_source");
                return $"{src.GetProperty("doc_id").GetString()}_{src.GetProperty("chunk_id").GetInt32()}";
            })
            .Select(g => g.OrderByDescending(h => h.GetProperty("_score").GetSingle()).First())
            .ToList();

        _logger.LogDebug($"After deduplication: {deduped.Count} hits");

        var filtered = deduped.Where(hit =>
        {
            var score = hit.GetProperty("_score").GetSingle();
            var source = hit.GetProperty("_source");
            var text = source.GetProperty("text").GetString() ?? "";
            var title = source.GetProperty("title").GetString() ?? "";
            var docId = source.GetProperty("doc_id").GetString() ?? "";

            // Always keep high-scoring documents
            if (score > 15.0)
            {
                _logger.LogDebug($"Keeping high-score doc: {docId} (score: {score})");
                return true;
            }

            var relevanceScore = CalculateRelevanceScore(text, title, originalQuery);
            var isRelevant = relevanceScore > 0.3; // Lowered threshold from 0.5 to 0.3 for baseline search

            _logger.LogDebug($"Doc: {docId}, Score: {score}, Relevance: {relevanceScore:F2}, Keep: {isRelevant}");

            // Log why documents are being filtered out
            if (!isRelevant)
            {
                _logger.LogWarning($"Filtering out doc {docId} with ES score {score} and relevance {relevanceScore:F2}");
                var keywords = ExtractKeywords(originalQuery, new HashSet<string> { /* your stop words */ });
                _logger.LogDebug($"Query keywords: {string.Join(", ", keywords)}");
                _logger.LogDebug($"Document text sample: {text.Substring(0, Math.Min(200, text.Length))}");
            }

            return isRelevant;
        })
        .OrderByDescending(h => h.GetProperty("_score").GetSingle())
        .Take(size)
        .ToList();

        _logger.LogInformation($"Final filtered results: {filtered.Count} out of {hits.Count} initial hits");

        var filteredResponse = new
        {
            took = resultDoc.RootElement.GetProperty("took").GetInt32(),
            timed_out = resultDoc.RootElement.GetProperty("timed_out").GetBoolean(),
            _shards = resultDoc.RootElement.GetProperty("_shards"),
            hits = new
            {
                total = new
                {
                    value = filtered.Count,
                    relation = "eq"
                },
                max_score = filtered.Any() ? filtered.Max(h => h.GetProperty("_score").GetSingle()) : 0,
                hits = filtered
            }
        };

        return JsonSerializer.Serialize(filteredResponse, new JsonSerializerOptions
        {
            WriteIndented = true
        });
    }

    //private async Task<string> FilterAndDeduplicateResults(string json, int size, string originalQuery)
    //{
    //    using var resultStream = new MemoryStream(Encoding.UTF8.GetBytes(json));
    //    using var resultDoc = await JsonDocument.ParseAsync(resultStream);

    //    var hits = resultDoc.RootElement
    //        .GetProperty("hits")
    //        .GetProperty("hits")
    //        .EnumerateArray()
    //        .ToList();

    //    _logger.LogDebug($"Initial hits count: {hits.Count} for query: '{originalQuery}'");

    //    var deduped = hits
    //        .GroupBy(h =>
    //        {
    //            var src = h.GetProperty("_source");
    //            return $"{src.GetProperty("doc_id").GetString()}_{src.GetProperty("chunk_id").GetInt32()}";
    //        })
    //        .Select(g => g.OrderByDescending(h => h.GetProperty("_score").GetSingle()).First())
    //        .ToList();

    //    _logger.LogDebug($"After deduplication: {deduped.Count} hits");

    //    var filtered = deduped.Where(hit =>
    //    {
    //        var score = hit.GetProperty("_score").GetSingle();
    //        var source = hit.GetProperty("_source");
    //        var text = source.GetProperty("text").GetString() ?? "";
    //        var title = source.GetProperty("title").GetString() ?? "";
    //        var docId = source.GetProperty("doc_id").GetString() ?? "";

    //        if (score > 15.0)
    //        {
    //            _logger.LogDebug($"Keeping high-score doc: {docId} (score: {score})");
    //            return true;
    //        }

    //        var relevanceScore = CalculateRelevanceScore(text, title, originalQuery);
    //        var isRelevant = relevanceScore > 0.5;

    //        _logger.LogDebug($"Doc: {docId}, Score: {score}, Relevance: {relevanceScore:F2}, Keep: {isRelevant}");

    //        return isRelevant;
    //    })
    //    .OrderByDescending(h => h.GetProperty("_score").GetSingle())
    //    .Take(size)
    //    .ToList();

    //    _logger.LogInformation($"Final filtered results: {filtered.Count} out of {hits.Count} initial hits");

    //    var filteredResponse = new
    //    {
    //        took = resultDoc.RootElement.GetProperty("took").GetInt32(),
    //        timed_out = resultDoc.RootElement.GetProperty("timed_out").GetBoolean(),
    //        _shards = resultDoc.RootElement.GetProperty("_shards"),
    //        hits = new
    //        {
    //            total = new
    //            {
    //                value = filtered.Count,
    //                relation = "eq"
    //            },
    //            max_score = filtered.Any() ? filtered.Max(h => h.GetProperty("_score").GetSingle()) : 0,
    //            hits = filtered
    //        }
    //    };

    //    return JsonSerializer.Serialize(filteredResponse, new JsonSerializerOptions
    //    {
    //        WriteIndented = true
    //    });
    //}

    private double CalculateRelevanceScore(string documentText, string title, string query)
    {
        var stopWords = new HashSet<string>
        {
            "the", "is", "at", "which", "on", "a", "an", "and", "or", "but",
            "in", "with", "to", "for", "of", "as", "by", "that", "this", "it",
            "from", "be", "are", "was", "were", "been", "what", "when", "where",
            "who", "why", "how", "does", "do", "did", "will", "would", "could",
            "should", "may", "might", "must", "can", "has", "have", "had",
            "about", "after", "all", "also", "am", "an", "any", "because",
            "before", "being", "between", "both", "each", "few", "if",
            "into", "more", "most", "no", "not", "only", "other", "out",
            "over", "same", "so", "some", "such", "than", "their", "them",
            "then", "there", "these", "they", "through", "too", "under",
            "up", "very", "while", "will", "with", "you", "your"
        };

        var queryKeywords = ExtractKeywords(query, stopWords);
        if (!queryKeywords.Any()) return 0.0;

        var docLower = documentText.ToLower();
        var titleLower = title.ToLower();
        var combinedText = $"{titleLower} {docLower}";

        double keywordScore = 0;
        double phraseScore = 0;
        double titleScore = 0;

        foreach (var keyword in queryKeywords)
        {
            if (combinedText.Contains(keyword))
            {
                keywordScore += 1.0;

                if (titleLower.Contains(keyword))
                {
                    titleScore += 2.0;
                }
            }
        }
        keywordScore /= queryKeywords.Count;

        if (queryKeywords.Count > 1)
        {
            var queryLower = query.ToLower();
            var words = combinedText.Split(' ');
            for (int i = 0; i < words.Length - queryKeywords.Count; i++)
            {
                var window = string.Join(" ", words.Skip(i).Take(queryKeywords.Count * 2));
                var matchCount = queryKeywords.Count(kw => window.Contains(kw));
                if (matchCount == queryKeywords.Count)
                {
                    phraseScore = 1.0;
                    break;
                }
            }
        }

        var ngramScore = CalculateNgramScore(combinedText, query);
        var finalScore = (keywordScore * 0.4) +
                        (phraseScore * 0.3) +
                        (titleScore * 0.2) +
                        (ngramScore * 0.1);

        return Math.Min(finalScore, 1.0);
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
