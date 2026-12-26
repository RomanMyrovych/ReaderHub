using System;

namespace BookHub.Core.Reliability;

/// <summary>
/// Unified result wrapper for robust, predictable error handling without unhandled exceptions.
/// </summary>
public class OperationResult
{
    public bool IsSuccess { get; }
    public string? ErrorMessage { get; }
    public Exception? Exception { get; }

    public bool IsFailure => !IsSuccess;

    protected OperationResult(bool isSuccess, string? errorMessage, Exception? exception = null)
    {
        IsSuccess = isSuccess;
        ErrorMessage = errorMessage;
        Exception = exception;
    }

    public static OperationResult Success() => new(true, null);

    public static OperationResult Failure(string errorMessage, Exception? exception = null) =>
        new(false, errorMessage, exception);

    public static implicit operator bool(OperationResult result) => result.IsSuccess;

    public override string ToString() =>
        IsSuccess ? "Success" : $"Failure: {ErrorMessage}";
}

/// <summary>
/// Strongly-typed operation result carrying a value on success or detailed error info on failure.
/// </summary>
public sealed class OperationResult<T> : OperationResult
{
    public T? Value { get; }

    private OperationResult(bool isSuccess, T? value, string? errorMessage, Exception? exception = null)
        : base(isSuccess, errorMessage, exception)
    {
        Value = value;
    }

    public static OperationResult<T> Success(T value) => new(true, value, null);

    public new static OperationResult<T> Failure(string errorMessage, Exception? exception = null) =>
        new(false, default, errorMessage, exception);

    public static implicit operator OperationResult<T>(T value) => Success(value);

    public override string ToString() =>
        IsSuccess ? $"Success({Value})" : $"Failure: {ErrorMessage}";
}
