namespace BuildingGIS.Domain.Common;

public class Result
{
    protected Result(bool ok, Error? error)
    {
        IsSuccess = ok;
        Error = error;
    }

    public bool IsSuccess { get; }
    public Error? Error { get; }

    public static Result Ok() => new(true, null);
    public static Result<T> Ok<T>(T value) => new(value, null);
    public static Result<T> Fail<T>(ErrorCode code, string safeMessage, bool retryable = false, string? correlationId = null)
        => new(default, new Error(code, correlationId ?? Guid.NewGuid().ToString("N"), retryable, safeMessage));
    public static Result Fail(ErrorCode code, string safeMessage, bool retryable = false, string? correlationId = null)
        => new(false, new Error(code, correlationId ?? Guid.NewGuid().ToString("N"), retryable, safeMessage));
}

public sealed class Result<T> : Result
{
    internal Result(T? value, Error? error) : base(error == null, error)
    {
        Value = value;
    }

    public T? Value { get; }
}
