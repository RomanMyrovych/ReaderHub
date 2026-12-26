namespace BookHub.Core.Sanity;

/// <summary>
/// Result of the Sanity Gatekeeper express validation.
/// </summary>
public sealed class ValidationResult
{
    public bool IsValid { get; init; }
    public string ErrorCode { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string ErrorMessage => Message;
    public string SuggestedRescueFormat { get; init; } = string.Empty; // "md", "pdf" or empty

    public static ValidationResult Success() => new()
    {
        IsValid = true,
        ErrorCode = "OK",
        Message = "Файл валідний"
    };

    public static ValidationResult Failed(string errorCode, string message, string suggestedRescueFormat = "md") => new()
    {
        IsValid = false,
        ErrorCode = errorCode,
        Message = message,
        SuggestedRescueFormat = suggestedRescueFormat
    };
}
