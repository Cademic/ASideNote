namespace ASideNote.Application.Common.Exceptions;

/// <summary>
/// Thrown when an authenticated user is not allowed to perform an action (permission / no-access).
/// Mapped by ExceptionHandlingMiddleware to HTTP 403 with body { "code": Code, "message": Message }.
/// Use UnauthorizedAccessException only for genuine authentication failures (bad credentials, expired tokens), which map to 401.
/// </summary>
public sealed class ForbiddenException : Exception
{
    public const string DefaultCode = "forbidden";
    public const string EmailUnverifiedCode = "email_unverified";

    public ForbiddenException(string message, string code = DefaultCode)
        : base(message)
    {
        Code = string.IsNullOrWhiteSpace(code) ? DefaultCode : code;
    }

    /// <summary>Machine-readable error code: "forbidden" or "email_unverified".</summary>
    public string Code { get; }
}
