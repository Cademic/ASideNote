namespace ASideNote.Application.DTOs.Auth;

/// <summary>
/// Body of POST /auth/register (202). Identical whether the email was new or already registered,
/// so the endpoint can't be used to find out which emails have accounts. No tokens: the user signs in next.
/// </summary>
public sealed class RegisterResponse
{
    public string Message { get; set; } = string.Empty;
}
