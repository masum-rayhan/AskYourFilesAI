namespace AskYourDocs.Presentation.Interfaces;

public interface ISearchService
{
    Task<string> SearchBaselineAsync(string query, int from = 0, int size = 10);
    Task<string> SearchHybridAsync(string query, int from = 0, int size = 10);
}
