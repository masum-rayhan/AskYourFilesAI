using AskYourDocs.Presentation.Entity;
using AskYourDocs.Presentation.Interfaces;
using AskYourDocs.Presentation.Settings;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;

namespace AskYourDocs.Presentation.Services;

public class IngestService : IIngestService
{
    private readonly IHttpClientFactory _factory;
    private readonly ElasticsearchSettings _es;
    private readonly OllamaSettings _ol;
    private readonly ITextChunker _chunker;
    private readonly IConfiguration _config;
    private readonly ILogger<IngestService> _logger;

    public IngestService(
        IHttpClientFactory factory,
        IOptions<ElasticsearchSettings> es,
        IOptions<OllamaSettings> ol,
        ITextChunker chunker,
        IConfiguration config,
        ILogger<IngestService> logger) 
    {
        _factory = factory;
        _es = es.Value;
        _ol = ol.Value;
        _chunker = chunker;
        _config = config;
        _logger = logger;
    }

    public async Task<(int indexed, IEnumerable<string> files, string folder)> IngestAsync(
        string? overrideFolder = null, int chunkSize = 800, int chunkOverlap = 100)
    {
        var defaultFolder = _config["Ingest:DataFolder"] ?? "E:\\Projects\\searchboost\\data";
        var root = string.IsNullOrWhiteSpace(overrideFolder) ? defaultFolder : overrideFolder;

        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Data folder not found: {root}");

        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
            .Where(p => p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .ToList();

        _logger.LogInformation("[Ingest] Root: {Root}", root);
        _logger.LogInformation("[Ingest] Files: {Files}", files.Count == 0 ? "(none)" : string.Join(", ", files.Select(Path.GetFileName)));

        if (files.Count == 0)
            throw new InvalidOperationException($"No .txt/.md files in {root}");

        var es = _factory.CreateClient("es");
        var ol = _factory.CreateClient("ollama");

        var docs = new List<EsDoc>();
        var now = DateTime.UtcNow.ToString("o");

        foreach (var path in files)
        {
            var text = await File.ReadAllTextAsync(path);
            var title = Path.GetFileName(path);    
            var docId = Path.GetFileNameWithoutExtension(path); 

            foreach (var (chunkText, chunkId) in _chunker.Chunk(text, chunkSize, chunkOverlap))
            {
                var embReq = new { model = _ol.EmbedModel, prompt = chunkText };
                var embRes = await ol.PostAsync("/api/embeddings",
                    new StringContent(JsonSerializer.Serialize(embReq), Encoding.UTF8, "application/json"));
                embRes.EnsureSuccessStatusCode();

                using var s = await embRes.Content.ReadAsStreamAsync();
                using var j = await JsonDocument.ParseAsync(s);

                if (!j.RootElement.TryGetProperty("embedding", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    throw new Exception($"Embedding missing for {title} chunk {chunkId}");

                var vector = arr.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                docs.Add(new EsDoc
                {
                    Text = chunkText,
                    Title = title,
                    DocId = docId,
                    ChunkId = chunkId,
                    Keywords = _chunker.ExtractKeywords(chunkText),
                    CreatedAt = now,
                    Embedding = vector
                });
            }
        }

        var nd = new StringBuilder(docs.Count * 256);
        foreach (var d in docs)
        {
            nd.Append("{\"index\":{\"_index\":\"").Append(_es.Index).Append("\"}}\n");
            nd.Append(JsonSerializer.Serialize(d)).Append('\n');
        }

        var bulk = await es.PostAsync("/_bulk?refresh=true",
            new StringContent(nd.ToString(), Encoding.UTF8, "application/x-ndjson"));

        var bulkBody = await bulk.Content.ReadAsStringAsync();

        if (!bulk.IsSuccessStatusCode)
            throw new Exception($"Bulk failed: {bulk.StatusCode} {bulkBody}");

        using (var bj = JsonDocument.Parse(bulkBody))
        {
            if (bj.RootElement.TryGetProperty("errors", out var errorsProp) && errorsProp.GetBoolean())
            {
                var items = bj.RootElement.GetProperty("items");
                for (int i = 0; i < items.GetArrayLength(); i++)
                {
                    var indexObj = items[i].GetProperty("index");
                    if (indexObj.TryGetProperty("error", out var eobj))
                    {
                        var reason = eobj.TryGetProperty("reason", out var r) ? r.GetString() : "(no reason)";
                        var typ = eobj.TryGetProperty("type", out var t) ? t.GetString() : "(no type)";
                        throw new Exception($"Bulk item error[{i}]: {typ} - {reason}");
                    }
                }
                throw new Exception("Bulk indexing reported errors but none were parsed.");
            }
        }

        _logger.LogInformation("[Ingest] Indexed {Count} chunks into {Index}", docs.Count, _es.Index);
        return (docs.Count, files.Select(Path.GetFileName), root);
    }
}
