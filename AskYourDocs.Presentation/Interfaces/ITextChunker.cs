namespace AskYourDocs.Presentation.Interfaces
{
    public interface ITextChunker
    {
        IEnumerable<(string chunk, int id)> Chunk(string text, int size, int overlap);
        string[] ExtractKeywords(string text);
    }
}
