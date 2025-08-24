namespace AskYourDocs.Presentation.Interfaces;

public interface IIngestService
{
    Task<(int indexed, IEnumerable<string> files, string folder)> IngestAsync(string? overrideFolder = null, int chunkSize = 800, int chunkOverlap = 100);
}
