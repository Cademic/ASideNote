using ASideNote.Application.Interfaces;

namespace ASideNote.API.Services;

public sealed class BoardPresenceService : IBoardPresenceService
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (Guid UserId, string DisplayName, string Role, string? ProfilePictureKey, HashSet<Guid> BoardIds)> _byConnection = new();

    public void AddPresence(Guid boardId, string connectionId, Guid userId, string displayName, string role, string? profilePictureKey)
    {
        lock (_lock)
        {
            if (!_byConnection.TryGetValue(connectionId, out var entry))
            {
                entry = (userId, displayName, role, profilePictureKey, new HashSet<Guid>());
                _byConnection[connectionId] = entry;
            }
            entry.BoardIds.Add(boardId);
            _byConnection[connectionId] = (entry.UserId, entry.DisplayName, role, profilePictureKey, entry.BoardIds);
        }
    }

    public IReadOnlyList<Guid> RemovePresence(string connectionId)
    {
        lock (_lock)
        {
            if (!_byConnection.Remove(connectionId, out var entry))
                return Array.Empty<Guid>();
            return entry.BoardIds.ToList();
        }
    }

    public IReadOnlyList<(Guid UserId, string DisplayName, string Role, string? ProfilePictureKey)> GetPresence(Guid boardId)
    {
        lock (_lock)
        {
            var seen = new HashSet<Guid>();
            var list = new List<(Guid, string, string, string?)>();
            foreach (var (userId, displayName, role, profilePictureKey, boardIds) in _byConnection.Values)
            {
                if (boardIds.Contains(boardId) && seen.Add(userId))
                    list.Add((userId, displayName, role, profilePictureKey));
            }
            return list;
        }
    }

    public bool IsConnectionInBoard(Guid boardId, string connectionId, Guid userId)
    {
        lock (_lock)
        {
            return _byConnection.TryGetValue(connectionId, out var entry)
                && entry.UserId == userId
                && entry.BoardIds.Contains(boardId);
        }
    }

    public Guid? LeaveBoard(Guid boardId, string connectionId)
    {
        lock (_lock)
        {
            if (!_byConnection.TryGetValue(connectionId, out var entry))
                return null;
            var removed = entry.BoardIds.Remove(boardId);
            if (entry.BoardIds.Count == 0)
                _byConnection.Remove(connectionId);
            return removed ? entry.UserId : null;
        }
    }
}
