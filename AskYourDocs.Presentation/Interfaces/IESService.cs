namespace AskYourDocs.Presentation.Interfaces
{
    public interface IESService
    {
        Task IndexAsync(CancellationToken ct = default);
    }
}
