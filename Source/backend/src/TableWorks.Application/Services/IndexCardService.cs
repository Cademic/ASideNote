using Microsoft.EntityFrameworkCore;
using ASideNote.Application.DTOs.Common;
using ASideNote.Application.DTOs.IndexCards;
using ASideNote.Application.DTOs.Tags;
using ASideNote.Application.Helpers;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class IndexCardService : IIndexCardService
{
    private readonly IRepository<IndexCard> _cardRepo;
    private readonly IRepository<IndexCardTag> _cardTagRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImageStorageService _imageStorage;
    private readonly IUserStorageService _userStorage;
    private readonly IBoardAccessService _boardAccess;
    private readonly IBoardHubBroadcaster _boardHub;
    private readonly ITagService _tagService;

    public IndexCardService(
        IRepository<IndexCard> cardRepo,
        IRepository<IndexCardTag> cardTagRepo,
        IUnitOfWork unitOfWork,
        IImageStorageService imageStorage,
        IUserStorageService userStorage,
        IBoardAccessService boardAccess,
        IBoardHubBroadcaster boardHub,
        ITagService tagService)
    {
        _cardRepo = cardRepo;
        _cardTagRepo = cardTagRepo;
        _unitOfWork = unitOfWork;
        _imageStorage = imageStorage;
        _userStorage = userStorage;
        _boardAccess = boardAccess;
        _boardHub = boardHub;
        _tagService = tagService;
    }

    public async Task<PaginatedResponse<IndexCardSummaryDto>> GetIndexCardsAsync(Guid userId, IndexCardListQuery query, CancellationToken cancellationToken = default)
    {
        IQueryable<IndexCard> q;

        if (query.BoardId.HasValue && await _boardAccess.HasReadAccessAsync(userId, query.BoardId.Value, cancellationToken))
        {
            q = _cardRepo.Query()
                .Where(c => c.BoardId == query.BoardId.Value && !c.IsArchived)
                .Include(c => c.IndexCardTags)
                    .ThenInclude(ct => ct.Tag)
                .AsQueryable();
        }
        else
        {
            q = _cardRepo.Query()
                .Where(c => c.UserId == userId && !c.IsArchived)
                .Include(c => c.IndexCardTags)
                    .ThenInclude(ct => ct.Tag)
                .AsQueryable();

            if (query.BoardId.HasValue)
                q = q.Where(c => c.BoardId == query.BoardId.Value);
        }

        if (query.FolderId.HasValue)
            q = q.Where(c => c.FolderId == query.FolderId.Value);

        if (query.ProjectId.HasValue)
            q = q.Where(c => c.ProjectId == query.ProjectId.Value);

        if (!string.IsNullOrWhiteSpace(query.TagIds))
        {
            var tagIdList = query.TagIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => Guid.TryParse(s.Trim(), out var g) ? g : (Guid?)null)
                .Where(g => g.HasValue)
                .Select(g => g!.Value)
                .ToList();

            if (tagIdList.Count > 0)
                q = q.Where(c => c.IndexCardTags.Any(ct => tagIdList.Contains(ct.TagId)));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
            q = q.Where(c => c.Title != null && c.Title.Contains(query.Search));

        // Count before pagination
        var total = await q.CountAsync(cancellationToken);

        // Sorting
        q = query.SortBy?.ToLowerInvariant() switch
        {
            "createdat" => query.SortOrder == "asc" ? q.OrderBy(c => c.CreatedAt) : q.OrderByDescending(c => c.CreatedAt),
            "title" => query.SortOrder == "asc" ? q.OrderBy(c => c.Title) : q.OrderByDescending(c => c.Title),
            _ => query.SortOrder == "asc" ? q.OrderBy(c => c.UpdatedAt) : q.OrderByDescending(c => c.UpdatedAt),
        };

        // Pagination
        var cards = await q
            .Skip((query.Page - 1) * query.Limit)
            .Take(query.Limit)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var items = cards.Select(MapToSummary).ToList();

        return new PaginatedResponse<IndexCardSummaryDto>
        {
            Items = items,
            Page = query.Page,
            Limit = query.Limit,
            Total = total
        };
    }

    public async Task<IndexCardDetailDto> CreateIndexCardAsync(Guid userId, CreateIndexCardRequest request, CancellationToken cancellationToken = default)
    {
        if (request.BoardId.HasValue && !await _boardAccess.HasWriteAccessAsync(userId, request.BoardId.Value, cancellationToken))
            throw new ForbiddenException("You do not have permission to add index cards to this board.");

        // Only the current user's own tags can be attached (unknown/foreign tag -> 404).
        var tagIds = await _tagService.EnsureOwnedTagIdsAsync(userId, request.TagIds, cancellationToken);

        var now = DateTime.UtcNow;
        var card = new IndexCard
        {
            UserId = userId,
            Title = request.Title,
            Content = request.Content,
            FolderId = request.FolderId,
            ProjectId = request.ProjectId,
            BoardId = request.BoardId,
            PositionX = request.PositionX,
            PositionY = request.PositionY,
            Width = request.Width,
            Height = request.Height,
            Color = request.Color,
            Rotation = request.Rotation,
            CreatedAt = now,
            UpdatedAt = now,
            LastSavedAt = now
        };

        await _cardRepo.AddAsync(card, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Add tags
        if (tagIds.Count > 0)
        {
            foreach (var tagId in tagIds)
            {
                await _cardTagRepo.AddAsync(new IndexCardTag { IndexCardId = card.Id, TagId = tagId }, cancellationToken);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        if (card.BoardId.HasValue)
            await _boardHub.NotifyIndexCardAddedAsync(card.BoardId.Value, card.Id, cancellationToken);

        return await GetIndexCardByIdAsync(userId, card.Id, cancellationToken);
    }

    public async Task<IndexCardDetailDto> GetIndexCardByIdAsync(Guid userId, Guid cardId, CancellationToken cancellationToken = default)
    {
        var card = await _cardRepo.Query()
            .Include(c => c.IndexCardTags)
                .ThenInclude(ct => ct.Tag)
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == cardId, cancellationToken)
            ?? throw new KeyNotFoundException("Index card not found.");

        if (card.UserId != userId)
        {
            if (card.BoardId is null || !await _boardAccess.HasReadAccessAsync(userId, card.BoardId.Value, cancellationToken))
                throw new KeyNotFoundException("Index card not found.");
        }

        return MapToDetail(card);
    }

    public async Task PatchIndexCardAsync(Guid userId, Guid cardId, PatchIndexCardRequest request, CancellationToken cancellationToken = default)
    {
        var card = await _cardRepo.Query()
            .FirstOrDefaultAsync(c => c.Id == cardId, cancellationToken)
            ?? throw new KeyNotFoundException("Index card not found.");

        if (!await CanWriteCardAsync(userId, card, cancellationToken))
            throw new KeyNotFoundException("Index card not found.");

        if (request.Content is not null)
        {
            var oldUrls = HtmlImageUrls.GetImageUrls(card.Title ?? "").Concat(HtmlImageUrls.GetImageUrls(card.Content ?? "")).ToHashSet();
            var newUrls = HtmlImageUrls.GetImageUrls(request.PatchTitle ? (request.Title ?? "") : (card.Title ?? ""))
                .Concat(HtmlImageUrls.GetImageUrls(request.Content))
                .ToHashSet();
            var removedUrls = oldUrls.Except(newUrls).ToList();
            foreach (var url in removedUrls)
            {
                var key = await _imageStorage.DeleteByUrlIfOwnedAsync(url, cancellationToken);
                if (key is not null)
                    await _userStorage.RecordDeletionByKeyAsync(key, cancellationToken);
            }
        }

        if (request.PatchTitle)
            card.Title = request.Title;
        if (request.Content is not null)
            card.Content = request.Content;
        if (request.PositionX.HasValue)
            card.PositionX = request.PositionX;
        if (request.PositionY.HasValue)
            card.PositionY = request.PositionY;
        if (request.Width.HasValue)
            card.Width = request.Width;
        if (request.Height.HasValue)
            card.Height = request.Height;
        if (request.Color is not null)
            card.Color = request.Color;
        if (request.Rotation.HasValue)
            card.Rotation = request.Rotation;
        card.UpdatedAt = DateTime.UtcNow;
        card.LastSavedAt = DateTime.UtcNow;
        _cardRepo.Update(card);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (card.BoardId.HasValue)
        {
            var payload = new { id = card.Id, positionX = card.PositionX, positionY = card.PositionY, title = card.Title, content = card.Content, width = card.Width, height = card.Height, color = card.Color, rotation = card.Rotation };
            await _boardHub.NotifyIndexCardUpdatedAsync(card.BoardId.Value, cardId, payload, cancellationToken);
        }
    }

    public async Task DeleteIndexCardAsync(Guid userId, Guid cardId, CancellationToken cancellationToken = default)
    {
        var card = await _cardRepo.Query()
            .FirstOrDefaultAsync(c => c.Id == cardId, cancellationToken)
            ?? throw new KeyNotFoundException("Index card not found.");

        if (!await CanWriteCardAsync(userId, card, cancellationToken))
            throw new KeyNotFoundException("Index card not found.");

        var urls = HtmlImageUrls.GetImageUrls(card.Title ?? "").Concat(HtmlImageUrls.GetImageUrls(card.Content ?? "")).ToList();
        foreach (var url in urls)
        {
            var key = await _imageStorage.DeleteByUrlIfOwnedAsync(url, cancellationToken);
            if (key is not null)
                await _userStorage.RecordDeletionByKeyAsync(key, cancellationToken);
        }

        var boardId = card.BoardId;
        _cardRepo.Delete(card);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (boardId.HasValue)
            await _boardHub.NotifyIndexCardDeletedAsync(boardId.Value, cardId, cancellationToken);
    }

    private async Task<bool> CanWriteCardAsync(Guid userId, IndexCard card, CancellationToken cancellationToken)
    {
        if (card.BoardId is null)
            return card.UserId == userId;
        return await _boardAccess.HasWriteAccessAsync(userId, card.BoardId.Value, cancellationToken);
    }

    private static IndexCardSummaryDto MapToSummary(IndexCard card) => new()
    {
        Id = card.Id,
        Title = card.Title,
        Content = card.Content,
        FolderId = card.FolderId,
        ProjectId = card.ProjectId,
        Tags = card.IndexCardTags.Select(ct => new TagDto
        {
            Id = ct.Tag!.Id,
            Name = ct.Tag.Name,
            Color = ct.Tag.Color
        }).ToList(),
        CreatedAt = card.CreatedAt,
        UpdatedAt = card.UpdatedAt,
        PositionX = card.PositionX,
        PositionY = card.PositionY,
        Width = card.Width,
        Height = card.Height,
        Color = card.Color,
        Rotation = card.Rotation
    };

    private static IndexCardDetailDto MapToDetail(IndexCard card) => new()
    {
        Id = card.Id,
        Title = card.Title,
        Content = card.Content,
        FolderId = card.FolderId,
        ProjectId = card.ProjectId,
        Tags = card.IndexCardTags.Select(ct => new TagDto
        {
            Id = ct.Tag!.Id,
            Name = ct.Tag.Name,
            Color = ct.Tag.Color
        }).ToList(),
        CreatedAt = card.CreatedAt,
        UpdatedAt = card.UpdatedAt,
        LastSavedAt = card.LastSavedAt,
        PositionX = card.PositionX,
        PositionY = card.PositionY,
        Width = card.Width,
        Height = card.Height,
        Color = card.Color,
        Rotation = card.Rotation
    };
}
