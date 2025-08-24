using AskYourDocs.Presentation.Interfaces;
using AskYourDocs.Presentation.Settings;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;

namespace AskYourDocs.Presentation.Services;

public class ESService : IESService
{
    private readonly IHttpClientFactory _factory;
    private readonly ElasticsearchSettings _es;
    private readonly ILogger<ESService> _logger;

    public ESService(IHttpClientFactory factory, IOptions<ElasticsearchSettings> es, ILogger<ESService> logger)
    {
        _factory = factory;
        _es = es.Value;
        _logger = logger;
    }

    public async Task IndexAsync(CancellationToken ct = default)
    {
        var es = _factory.CreateClient("es");

        var head = await es.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/{_es.Index}"), ct);
        if (head.IsSuccessStatusCode)
        {
            _logger.LogInformation("Index {Index} already exists.", _es.Index);
            return;
        }

        var body = new
        {
            settings = new
            {
                analysis = new
                {
                    analyzer = new
                    {
                        @default = new
                        {
                            type = "standard",
                            stopwords = "_english_"
                        }
                    }
                }
            },
            mappings = new
            {
                properties = new Dictionary<string, object>
                {
                    ["doc_id"] = new { type = "keyword" },
                    ["chunk_id"] = new { type = "integer" },
                    ["title"] = new { type = "text", fields = new { keyword = new { type = "keyword", ignore_above = 256 } } },
                    ["text"] = new { type = "text" },
                    ["keywords"] = new { type = "keyword" },
                    ["created_at"] = new { type = "date" },
                    ["embedding"] = new { type = "dense_vector", dims = _es.EmbeddingDims, index = true, similarity = _es.Similarity }
                }
            }
        };

        var res = await es.PutAsync(
            $"/{_es.Index}",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            ct);

        var payload = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _logger.LogError("Failed to create index {Index}. Status: {Status}. Body: {Body}", _es.Index, res.StatusCode, payload);
            res.EnsureSuccessStatusCode();
        }

        _logger.LogInformation("Created index {Index} with dense_vector mapping.", _es.Index);
    }
}
