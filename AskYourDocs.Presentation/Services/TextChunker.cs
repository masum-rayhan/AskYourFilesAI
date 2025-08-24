using AskYourDocs.Presentation.Interfaces;
using System.Text.RegularExpressions;

namespace AskYourDocs.Presentation.Services;

public class TextChunker : ITextChunker
{
    public IEnumerable<(string chunk, int id)> Chunk(string text, int size, int overlap)
    {
        text = Regex.Replace(text ?? string.Empty, @"\r\n|\r|\n", " ").Trim();
        if (size <= 0) yield break;

        var start = 0; var id = 0;
        var step = Math.Max(1, size - Math.Max(0, overlap));

        while (start < text.Length)
        {
            var take = Math.Min(size, text.Length - start);
            var slice = text.Substring(start, take).Trim();
            if (!string.IsNullOrWhiteSpace(slice))
                yield return (slice, id++);

            if (start + take >= text.Length) yield break;
            start += step;
        }
    }

    public string[] ExtractKeywords(string text) =>
        Regex.Matches((text ?? string.Empty).ToLowerInvariant(), "[a-z0-9]{5,}")
             .Select(m => m.Value)
             .GroupBy(x => x)
             .OrderByDescending(g => g.Count())
             .Take(10)
             .Select(g => g.Key)
             .ToArray();
}
