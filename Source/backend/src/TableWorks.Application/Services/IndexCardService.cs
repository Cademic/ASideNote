using Microsoft.EntityFrameworkCore;
using ASideNote.Application.DTOs.Common;
using ASideNote.Application.DTOs.IndexCards;
using ASideNote.Application.Helpers;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class IndexCardService : IIndexCardService
{
    private readonly IRepository<IndexCard> _cardRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImageStorageService _imageStorage;
    private readonly IUserStorageService _userStorage;
    private readonly IBoardAccessService _boardAccess;
    private readonly IBoardHubBroadcaster _boardHub;
    private readonly IOwnershipService _ownership;
    private readonly IRichTextSanitizer _html;

    public IndexCardService(
        IRepository<IndexCard> cardRepo,
        IUnitOfWork unitOfWork,
        IImageStorageService imageStorage,
        IUserStorageService userStorage,
        IBoardAccessService boardAccess,
        IBoardHubBroadcaster boardHub,
        IOwnershipService ownership,
        IRichTextSanitizer html)
    {
        _html = html;
        _ownership = ownership;
        _cardRepo = cardRepo;
        _unitOfWork = unitOfWork;
        _imageStorage = imageStorage;
        _userStorage = userStorage;
        _boardAccess = boardAccess;
        _boardHub = boardHub;
    }

    public async Task<PaginatedResponse<IndexCardSummaryDto>> GetIndexCardsAsync(Guid userId, IndexCardListQuery query, CancellationToken cancellationToken = default)
    {
        IQueryable<IndexCard> q;

        if (query.BoardId.HasValue && await _boardAccess.HasReadAccessAsync(userId, query.BoardId.Value, cancellationToken))
        {
            q = _cardRepo.Query()
                .Where(c => c.BoardId == query.BoardId.Value && !c.IsArchived)
                .AsQueryable();
        }
        else
        {
            q = _cardRepo.Query()
                .Where(c => c.UserId == userId && !c.IsArchived)
                .AsQueryable();

            if (query.BoardId.HasValue)
                q = q.Where(c => c.BoardId == query.BoardId.Value);
        }

        if (query.FolderId.HasValue)
            q = q.Where(c => c.FolderId == query.FolderId.Value);

        if (query.ProjectId.HasValue)
            q = q.Where(c => c.ProjectId == query.ProjectId.Value);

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

        // Only the current user's own folders can be attached (unknown/foreign -> 404), and a project
        // only by a member who can edit it (non-member -> 404, viewer -> 403).
        await _ownership.EnsureOwnedFolderAsync(userId, request.FolderId, cancellationToken);
        await _ownership.EnsureProjectAccessAsync(userId, request.ProjectId, requireEdit: true, cancellationToken);

        var now = DateTime.UtcNow;
        var card = new IndexCard
        {
            UserId = userId,
            Title = _html.Sanitize(request.Title),
            Content = _html.Sanitize(request.Content) ?? string.Empty,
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

        if (card.BoardId.HasValue)
            await _boardHub.NotifyIndexCardAddedAsync(card.BoardId.Value, card.Id, cancellationToken);

        return await GetIndexCardByIdAsync(userId, card.Id, cancellationToken);
    }

    public async Task<IndexCardDetailDto> GetIndexCardByIdAsync(Guid userId, Guid cardId, CancellationToken cancellationToken = default)
    {
        var card = await _cardRepo.Query()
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

        await EnsureCanWriteCardAsync(userId, card, cancellationToken);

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
            card.Title = _html.Sanitize(request.Title);
        if (request.Content is not null)
            card.Content = _html.Sanitize(request.Content)!;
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

        await EnsureCanWriteCardAsync(userId, card, cancellationToken);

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

    /// <summary>404 when the caller can't see the card at all; 403 when they can see it (board viewer) but not edit it.</summary>
    private async Task EnsureCanWriteCardAsync(Guid userId, IndexCard card, CancellationToken cancellationToken)
    {
        if (await CanWriteCardAsync(userId, card, cancellationToken))
            return;
        if (card.BoardId is not null && await _boardAccess.HasReadAccessAsync(userId, card.BoardId.Value, cancellationToken))
            throw new ForbiddenException("You do not have permission to edit this index card.");
        throw new KeyNotFoundException("Index card not found.");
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
