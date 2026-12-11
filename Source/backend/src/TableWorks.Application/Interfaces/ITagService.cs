using ASideNote.Application.DTOs.Tags;

namespace ASideNote.Application.Interfaces;

/// <summary>Tags are owned by a user; every operation is scoped to the given (current) user.</summary>
public interface ITagService
{
    Task<IReadOnlyList<TagDto>> GetTagsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<TagDto> CreateTagAsync(Guid userId, CreateTagRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes one of the user's tags. Another user's tag is reported as not found (404).</summary>
    Task DeleteTagAsync(Guid userId, Guid tagId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the distinct tag IDs after checking every one belongs to the user.
    /// Throws KeyNotFoundException ("Tag not found.", 404) if any ID is unknown or owned by someone else.
    /// </summary>
    Task<IReadOnlyList<Guid>> EnsureOwnedTagIdsAsync(Guid userId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default);
}
