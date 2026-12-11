namespace ASideNote.Application.Common.Exceptions;

/// <summary>
/// Thrown when a request conflicts with existing data (e.g. email already in use).
/// Mapped by ExceptionHandlingMiddleware to HTTP 409 with body { "error": "Conflict", "message": Message }.
/// </summary>
public sealed class ConflictException : Exception
{
    public ConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
