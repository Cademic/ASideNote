using System.Collections.Concurrent;

namespace ASideNote.API.Services;

/// <summary>
/// Tracks open BoardHub and NotebookHub connections per user so they can be aborted when that user's TokenVersion
/// is bumped. Each connection is stored with the TokenVersion its token carried at connect time; aborting removes
/// only connections whose version is older than the user's current one, so a client that reconnects with a fresh
/// token right after the bump isn't kicked again. In-memory, so it covers a single API instance.
/// </summary>
public sealed class HubConnectionRegistry
{
    private sealed record Entry(Guid UserId, int TokenVersion, Action Abort);

    private readonly ConcurrentDictionary<string, Entry> _connections = new();

    public void Register(string connectionId, Guid userId, int tokenVersion, Action abort) =>
        _connections[connectionId] = new Entry(userId, tokenVersion, abort);

    public void Unregister(string connectionId) => _connections.TryRemove(connectionId, out _);

    /// <summary>Aborts the user's connections whose token version is below <paramref name="currentTokenVersion"/>. Returns how many.</summary>
    public int AbortStaleConnections(Guid userId, int currentTokenVersion)
    {
        var aborted = 0;
        foreach (var (connectionId, entry) in _connections)
        {
            if (entry.UserId != userId || entry.TokenVersion >= currentTokenVersion)
                continue;
            if (_connections.TryRemove(connectionId, out _))
            {
                try { entry.Abort(); aborted++; }
                catch (Exception) { /* connection already gone */ }
            }
        }
        return aborted;
    }

    public int CountForUser(Guid userId) => _connections.Count(kv => kv.Value.UserId == userId);
}
