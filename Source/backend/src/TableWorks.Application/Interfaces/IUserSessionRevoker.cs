namespace ASideNote.Application.Interfaces;

/// <summary>
/// Called after a user's TokenVersion was bumped (password change, delete, deactivation, role change, admin delete)
/// so access tokens already issued stop working immediately: drops the cached TokenVersion and aborts the user's
/// open SignalR connections, which would otherwise keep running with the old token.
/// </summary>
public interface IUserSessionRevoker
{
    Task RevokeUserSessionsAsync(Guid userId, CancellationToken cancellationToken = default);
}
