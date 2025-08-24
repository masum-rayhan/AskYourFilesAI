namespace AskYourDocs.Presentation.Dtos;

public class GeneralResponse<T>
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public T? Data { get; set; }
    public object? Error { get; set; }

    public static GeneralResponse<T> Ok(T data, string? message = null)
        => new() { Success = true, Data = data, Message = message };

    public static GeneralResponse<T> Fail(string message, object? error = null)
        => new() { Success = false, Message = message, Error = error };
}
