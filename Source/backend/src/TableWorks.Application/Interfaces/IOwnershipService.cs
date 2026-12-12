namespace ASideNote.Application.Interfaces;

/// <summary>
/// Checks IDs the client passes in (folderId, projectId) before they're stored on an entity,
/// with owner-scoped queries.
/// </summary>
public interface IOwnershipService
{
    /// <summary>No-op for null. Throws KeyNotFoundException (404) unless the folder belongs to the user.</summary>
    Task EnsureOwnedFolderAsync(Guid userId, Guid? folderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// No-op for null. 404 when the user is neither owner nor member (they can't see the project);
    /// 403 when they're a Viewer and requireEdit is true. Owner and Editor pass.
    /// </summary>
    Task EnsureProjectAccessAsync(Guid userId, Guid? projectId, bool requireEdit, CancellationToken cancellationToken = default);
}
