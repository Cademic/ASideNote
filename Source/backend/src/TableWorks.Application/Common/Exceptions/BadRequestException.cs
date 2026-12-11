namespace ASideNote.Application.Common.Exceptions;

/// <summary>
/// Thrown for a request that is well-formed but can't be applied (e.g. wrong current password,
/// unchanged email). Mapped by ExceptionHandlingMiddleware to HTTP 400 with body
/// { "error": Error, "message": Message } — the same shape the controllers' other 400s use.
/// Never a 401, so the client never tries to refresh its session on it.
/// </summary>
public sealed class BadRequestException : Exception
{
    public BadRequestException(string message, string error = "BadRequest")
        : base(message)
    {
        Error = string.IsNullOrWhiteSpace(error) ? "BadRequest" : error;
    }

    /// <summary>Machine-readable error code, e.g. "InvalidPassword", "EmailUnchanged".</summary>
    public string Error { get; }
}
