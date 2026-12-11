namespace ASideNote.Application.DTOs.Users;

/// <summary>Minimal user info shown in realtime presence lists (board/notebook hubs).</summary>
public sealed class UserPresenceDisplayDto
{
    public string Username { get; set; } = string.Empty;
    public string? ProfilePictureKey { get; set; }
}
