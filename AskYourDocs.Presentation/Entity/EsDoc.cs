using System.Text.Json.Serialization;

namespace AskYourDocs.Presentation.Entity;

public class EsDoc
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("doc_id")]
    public string DocId { get; set; } = "";

    [JsonPropertyName("chunk_id")]
    public int ChunkId { get; set; }

    [JsonPropertyName("keywords")]
    public string[] Keywords { get; set; } = Array.Empty<string>();

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = "";

    [JsonPropertyName("embedding")]
    public float[] Embedding { get; set; } = Array.Empty<float>();
}

