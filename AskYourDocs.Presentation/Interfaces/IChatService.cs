using AskYourDocs.Presentation.Dtos;

namespace AskYourDocs.Presentation.Interfaces
{
    public interface IChatService
    {
        Task<ChatResponseDto> AskAsync(string question, int topK = 5);
    }
}
