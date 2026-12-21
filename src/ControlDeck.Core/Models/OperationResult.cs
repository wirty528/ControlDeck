namespace ControlDeck.Core.Models;

public sealed record OperationResult(bool Success, string Message, Exception? Error = null)
{
    public static OperationResult Ok(string message = "") => new(true, message);
    public static OperationResult Fail(string message, Exception? error = null) => new(false, message, error);
}

public sealed record OperationResult<T>(bool Success, T? Value, string Message, Exception? Error = null)
{
    public static OperationResult<T> Ok(T value, string message = "") => new(true, value, message);
    public static OperationResult<T> Fail(string message, Exception? error = null) => new(false, default, message, error);
}
