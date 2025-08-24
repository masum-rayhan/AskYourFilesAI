namespace AskYourDocs.Presentation.Settings;

public class ElasticsearchSettings
{
    public string BaseUrl { get; set; } = "http://localhost:9200";
    public string Index { get; set; } = "chunks";
}
