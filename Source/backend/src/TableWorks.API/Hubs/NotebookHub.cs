using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using ASideNote.Application.Interfaces;
using System.Security.Claims;
using System.Globalization;
using ASideNote.API.Services;
using ASideNote.Application.Services;

namespace ASideNote.API.Hubs;

[Authorize]
public sealed class NotebookHub : Hub
{
    public const string GroupPrefix = "notebook:";
    private readonly INotebookAccessService _notebookAccess;
    private readonly INotebookPresenceService _presence;
    private readonly IUserService _userService;
    private readonly IEmailVerificationStatusService _emailVerificationStatus;
    private readonly ILogger<NotebookHub> _logger;
    private readonly HubConnectionRegistry _connections;

    public NotebookHub(
        INotebookAccessService notebookAccess,
        INotebookPresenceService presence,
        IUserService userService,
        IEmailVerificationStatusService emailVerificationStatus,
        ILogger<NotebookHub> logger,
        HubConnectionRegistry connections)
    {
        _connections = connections;
        _notebookAccess = notebookAccess;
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
            _logger.LogInformation("NotebookHub: rejected connection for user {UserId} ({Status})", userId, status);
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
        var notebookIds = _presence.RemovePresence(Context.ConnectionId!);
        var userId = GetUserId();
        foreach (var notebookId in notebookIds)
        {
            if (userId.HasValue)
                await Clients.Group(GroupPrefix + notebookId.ToString()).SendAsync("UserLeft", userId.Value);
        }
        _connections.Unregister(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinNotebook(Guid notebookId)
    {
        var cancellationToken = Context.ConnectionAborted;
        var userId = GetUserId();
        if (userId is null)
        {
            _logger.LogWarning("JoinNotebook: User not authenticated.");
            throw new HubException("Unauthorized");
        }

        var hasAccess = await _notebookAccess.HasReadAccessAsync(userId.Value, notebookId, cancellationToken);
        if (!hasAccess)
        {
            _logger.LogWarning("JoinNotebook: User {UserId} has no read access to notebook {NotebookId}", userId, notebookId);
            throw new HubException("Access denied to this notebook.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupPrefix + notebookId.ToString(), cancellationToken);

        var displayName = (await _userService.GetPresenceDisplayAsync(userId.Value, cancellationToken))?.Username
            ?? userId.Value.ToString();

        _presence.AddPresence(notebookId, Context.ConnectionId!, userId.Value, displayName);

        var presenceList = _presence.GetPresence(notebookId)
            .Select(p => new { userId = p.UserId, displayName = p.DisplayName })
            .ToList();
        await Clients.Caller.SendAsync("PresenceList", presenceList, cancellationToken);
        await Clients.OthersInGroup(GroupPrefix + notebookId.ToString()).SendAsync("UserJoined", userId.Value, displayName, cancellationToken);

        _logger.LogDebug("JoinNotebook: User {UserId} joined notebook {NotebookId}", userId, notebookId);
    }

    public async Task LeaveNotebook(Guid notebookId)
    {
        var cancellationToken = Context.ConnectionAborted;
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupPrefix + notebookId.ToString(), cancellationToken);
        var leftUserId = _presence.LeaveNotebook(notebookId, Context.ConnectionId!);
        if (leftUserId.HasValue)
            await Clients.OthersInGroup(GroupPrefix + notebookId.ToString()).SendAsync("UserLeft", leftUserId.Value, cancellationToken);
    }

    /// <summary>Broadcast text cursor position within the notebook editor for collaborative editing.</summary>
    public async Task TextCursorPosition(Guid notebookId, int position)
    {
        var userId = GetUserId();
        if (userId is null) return;
        // Only connections that passed JoinNotebook's read-access check may broadcast to the notebook group.
        if (!_presence.IsConnectionInNotebook(notebookId, Context.ConnectionId, userId.Value))
        {
            _logger.LogDebug("TextCursorPosition: connection for user {UserId} has not joined notebook {NotebookId}; dropped", userId, notebookId);
            return;
        }

        var groupName = GroupPrefix + notebookId.ToString();
        await Clients.OthersInGroup(groupName).SendAsync("TextCursorPosition", userId.Value, position);
    }

    private Guid? GetUserId()
    {
        var sub = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? Context.User?.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var id) ? id : null;
    }
}
