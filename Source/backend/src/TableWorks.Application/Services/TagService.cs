using Microsoft.EntityFrameworkCore;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Tags;
using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class TagService : ITagService
{
    private readonly IRepository<Tag> _tagRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IDbExceptionClassifier _dbExceptions;

    public TagService(IRepository<Tag> tagRepo, IUnitOfWork unitOfWork, IDbExceptionClassifier dbExceptions)
    {
        _tagRepo = tagRepo;
        _unitOfWork = unitOfWork;
        _dbExceptions = dbExceptions;
    }

    public async Task<IReadOnlyList<TagDto>> GetTagsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await _tagRepo.Query()
            .Where(t => t.UserId == userId)
            .OrderBy(t => t.Name)
            .Select(t => new TagDto
            {
                Id = t.Id,
                Name = t.Name,
                Color = t.Color,
                // Only count the user's own notes carrying this tag.
                NoteCount = t.NoteTags.Count(nt => nt.Note != null && nt.Note.UserId == userId)
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<TagDto> CreateTagAsync(Guid userId, CreateTagRequest request, CancellationToken cancellationToken = default)
    {
        var exists = await _tagRepo.Query()
            .AnyAsync(t => t.UserId == userId && t.Name == request.Name, cancellationToken);
        if (exists)
            throw new ConflictException("A tag with this name already exists.");

        var tag = new Tag
        {
            UserId = userId,
            Name = request.Name,
            Color = request.Color,
            CreatedAt = DateTime.UtcNow
        };

        await _tagRepo.AddAsync(tag, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_dbExceptions.IsUniqueViolation(ex))
        {
            throw new ConflictException("A tag with this name already exists.", ex);
        }

        return new TagDto
        {
            Id = tag.Id,
            Name = tag.Name,
            Color = tag.Color,
            NoteCount = 0
        };
    }

    public async Task DeleteTagAsync(Guid userId, Guid tagId, CancellationToken cancellationToken = default)
    {
        var tag = await _tagRepo.Query()
            .FirstOrDefaultAsync(t => t.Id == tagId && t.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException("Tag not found.");

        _tagRepo.Delete(tag);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> EnsureOwnedTagIdsAsync(Guid userId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        var distinct = tagIds.Distinct().ToList();
        if (distinct.Count == 0)
            return distinct;

        var ownedCount = await _tagRepo.Query()
            .CountAsync(t => t.UserId == userId && distinct.Contains(t.Id), cancellationToken);
        if (ownedCount != distinct.Count)
            throw new KeyNotFoundException("Tag not found.");

        return distinct;
    }
}
