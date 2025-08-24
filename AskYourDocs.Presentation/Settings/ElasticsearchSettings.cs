namespace AskYourDocs.Presentation.Settings;

public class ElasticsearchSettings
{
    public string BaseUrl { get; set; } = "http://localhost:9200";
    public string Index { get; set; } = "chunks";
    public int EmbeddingDims { get; set; } = 768;
    public string Similarity { get; set; } = "cosine";
}
