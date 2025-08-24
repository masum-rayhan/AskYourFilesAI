namespace AskYourDocs.Presentation.Dtos;

public class ChatResponseDto
{
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public List<Citation> Citations { get; set; } = new();

    public class Citation
    {
        public string? DocId { get; set; }
        public string? Title { get; set; }
        public string? Snippet { get; set; }
    }
}
