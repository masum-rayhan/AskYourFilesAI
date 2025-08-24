namespace AskYourDocs.Presentation.Dtos
{
    public class SearchQueryDto
    {
        public string Query { get; set; } = "";
        public int From { get; set; } = 0;
        public int Size { get; set; } = 10;
    }
}
