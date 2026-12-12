using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using ASideNote.Application.Interfaces;
using System.Security.Claims;
using System.Globalization;
using ASideNote.API.Services;
using ASideNote.Application.Services;

namespace ASideNote.API.Hubs;

[Authorize]
public sealed class BoardHub : Hub
{
    public const string GroupPrefix = "board:";
    private const int MaxClientStringLength = 128;
    private readonly IBoardAccessService _boardAccess;
    private readonly IBoardPresenceService _presence;
    private readonly IUserService _userService;
    private readonly IEmailVerificationStatusService _emailVerificationStatus;
    private readonly ILogger<BoardHub> _logger;
    private readonly HubConnectionRegistry _connections;

    public BoardHub(
        IBoardAccessService boardAccess,
        IBoardPresenceService presence,
        IUserService userService,
        IEmailVerificationStatusService emailVerificationStatus,
        ILogger<BoardHub> logger,
        HubConnectionRegistry connections)
    {
        _connections = connections;
        _boardAccess = boardAccess;
        _presence = presence;
        _userService = userService;
        _emailVerificationStatus = emailVerificationStatus;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId() ?? throw new HubException("Unauthorized");

        var status = await _emailVerificationStatus.GetStatusAsync(userId, Context.ConnectionAborted);
        if (status != EmailVerificationStatus.Verified)
        {
            _logger.LogInformation("BoardHub: rejected connection for user {UserId} ({Status})", userId, status);
            throw new HubException(status == EmailVerificationStatus.Unverified ? "email_unverified" : "Unauthorized");
        }

        // Track the connection so it can be aborted if the user's TokenVersion is bumped while it's open.
        var tvRaw = Context.User?.FindFirst(TokenService.TokenVersionClaim)?.Value;
        var tokenVersion = tvRaw is not null && int.TryParse(tvRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var tv) ? tv : 0;
        var abort = Context.Abort;
        _connections.Register(Context.ConnectionId, userId, tokenVersion, abort);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var boardIds = _presence.RemovePresence(Context.ConnectionId!);
        var userId = GetUserId();
        foreach (var boardId in boardIds)
        {
            if (userId.HasValue)
                await Clients.Group(GroupPrefix + boardId.ToString()).SendAsync("UserLeft", userId.Value);
        }
        _connections.Unregister(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinBoard(Guid boardId)
    {
        var cancellationToken = Context.ConnectionAborted;
        var userId = GetUserId();
        if (userId is null)
        {
            _logger.LogWarning("JoinBoard: User not authenticated. Claims present: {HasUser}",
                Context.User != null);
            throw new HubException("Unauthorized");
        }

        var hasAccess = await _boardAccess.HasReadAccessAsync(userId.Value, boardId, cancellationToken);
        if (!hasAccess)
        {
            _logger.LogWarning("JoinBoard: User {UserId} has no read access to board {BoardId}", userId, boardId);
            throw new HubException("Access denied to this board.");
        }

        var role = await _boardAccess.GetRoleAsync(userId.Value, boardId, cancellationToken);

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupPrefix + boardId.ToString(), cancellationToken);

        var userRow = await _userService.GetPresenceDisplayAsync(userId.Value, cancellationToken);
        var displayName = userRow?.Username ?? userId.Value.ToString();
        var profilePictureKey = userRow?.ProfilePictureKey;

        _presence.AddPresence(boardId, Context.ConnectionId!, userId.Value, displayName, role, profilePictureKey);

        var presenceList = _presence.GetPresence(boardId)
            .Select(p => new { userId = p.UserId, displayName = p.DisplayName, role = p.Role, profilePictureKey = p.ProfilePictureKey })
            .ToList();
        await Clients.Caller.SendAsync("PresenceList", presenceList, cancellationToken);
        await Clients.OthersInGroup(GroupPrefix + boardId.ToString()).SendAsync("UserJoined", userId.Value, displayName, role, profilePictureKey, cancellationToken);

        _logger.LogDebug("JoinBoard: User {UserId} joined board {BoardId}", userId, boardId);
    }

    public async Task LeaveBoard(Guid boardId)
    {
        var cancellationToken = Context.ConnectionAborted;
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupPrefix + boardId.ToString(), cancellationToken);
        var leftUserId = _presence.LeaveBoard(boardId, Context.ConnectionId!);
        if (leftUserId.HasValue)
            await Clients.OthersInGroup(GroupPrefix + boardId.ToString()).SendAsync("UserLeft", leftUserId.Value, cancellationToken);
    }

    public async Task UserFocusingItem(Guid boardId, string itemType, string? itemId)
    {
        var userId = GetUserId();
        if (userId is null) return;
        // Only connections that passed JoinBoard's read-access check may broadcast to the board group.
        if (!_presence.IsConnectionInBoard(boardId, Context.ConnectionId, userId.Value))
        {
            _logger.LogDebug("UserFocusingItem: connection for user {UserId} has not joined board {BoardId}; dropped", userId, boardId);
            return;
        }
        if (IsTooLong(itemType) || IsTooLong(itemId)) return;

        var groupName = GroupPrefix + boardId.ToString();
        await Clients.OthersInGroup(groupName).SendAsync("UserFocusingItem", userId.Value, itemType ?? "", itemId);
    }

    /// <summary>Broadcast text cursor position within a note/card editor for collaborative editing.</summary>
    public async Task TextCursorPosition(Guid boardId, string itemType, string itemId, string field, int position)
    {
        var userId = GetUserId();
        if (userId is null) return;
        // Only connections that passed JoinBoard's read-access check may broadcast to the board group.
        if (!_presence.IsConnectionInBoard(boardId, Context.ConnectionId, userId.Value))
        {
            _logger.LogDebug("TextCursorPosition: connection for user {UserId} has not joined board {BoardId}; dropped", userId, boardId);
            return;
        }
        if (IsTooLong(itemType) || IsTooLong(itemId) || IsTooLong(field)) return;

        var groupName = GroupPrefix + boardId.ToString();
        await Clients.OthersInGroup(groupName).SendAsync("TextCursorPosition", userId.Value, itemType ?? "", itemId ?? "", field ?? "content", position);
    }

    private static bool IsTooLong(string? value) => value is not null && value.Length > MaxClientStringLength;

    private Guid? GetUserId()
    {
        var sub = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? Context.User?.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var id) ? id : null;
    }
}
