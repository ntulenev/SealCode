using Abstractions;

using Microsoft.AspNetCore.SignalR;

using Models;
using Models.Exceptions;

using SealCode.Hub;
using SealCode.Security;

using Transport;
using Transport.Models;

using SignalRHub = Microsoft.AspNetCore.SignalR.Hub;

namespace SealCode;

/// <summary>
/// SignalR hub for room interactions.
/// </summary>
#pragma warning disable CA1515 // Need for testing in mocks
public sealed class RoomHub : SignalRHub
#pragma warning restore CA1515
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RoomHub"/> class.
    /// </summary>
    /// <param name="sessions">The room participant service.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="observers">Independent delivery of committed edits to viewers.</param>
    /// <exception cref="ArgumentNullException">Thrown when a dependency is null.</exception>
    public RoomHub(IRoomSessionService sessions, ILogger<RoomHub> logger,
        IObserverUpdates observers)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(observers);
        _sessions = sessions;
        _logger = logger;
        _observers = observers;
    }

    /// <summary>
    /// Joins the specified room with a display name.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="displayName">The user display name.</param>
    /// <returns>The join result including the initial room state.</returns>
    [HubMethodName(HubContract.Methods.JoinRoom)]
    public async Task<JoinRoomResult> JoinRoomAsync(string roomId, string displayName)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        if (Context.GetActiveRoomId() is string activeRoomId
            && !string.Equals(activeRoomId, parsedRoomId.Value, StringComparison.Ordinal))
        {
            throw HubErrors.Create(HubErrorCode.InvalidInput, "Leave the current room before joining another room", legacyInput: true);
        }
        var wasMember = Context.GetActiveRoomId() is not null;
        var connectionId = new ConnectionId(Context.ConnectionId);
        RoomUser roomUser;
        try
        {
            roomUser = new RoomUser(displayName);
        }
        catch (ArgumentException)
        {
            throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid display name");
        }
        displayName = roomUser.Value;
        var subscribed = false;
        ParticipantRoomSnapshot snapshot;
        try
        {
            snapshot = await _sessions.JoinAsync(parsedRoomId, connectionId, roomUser, async () =>
            {
                await Groups.AddToGroupAsync(connectionId.Value, parsedRoomId.Value, Context.ConnectionAborted).ConfigureAwait(false);
                subscribed = true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (subscribed && !wasMember)
            {
                try
                {
                    await Groups.RemoveFromGroupAsync(connectionId.Value, parsedRoomId.Value, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupError) when (cleanupError is not OutOfMemoryException)
                {
                    _logger.LogWarning(cleanupError, "Failed to roll back group subscription for {RoomId}", parsedRoomId.Value);
                    Context.Abort();
                }
            }
            if (ex is AddRoomUserException)
            {
                throw HubErrors.Create(HubErrorCode.InvalidInput, ex.Message, legacyInput: true);
            }
            if (ex is RoomNotFoundException)
            {
                throw HubErrors.Create(HubErrorCode.RoomNotFound, "");
            }
            throw;
        }
        Context.SetActiveRoom(parsedRoomId.Value, displayName);
        var joinResult = CreateSyncResult(parsedRoomId, snapshot);
        Context.MarkJoined();
        await BroadcastAfterCommitAsync(() => Clients.GroupExcept(parsedRoomId.Value, connectionId.Value)
            .SendAsync(HubContract.Events.UserJoined, displayName, joinResult.Users, joinResult.PresenceRevision, CancellationToken.None),
            "Presence notification failed for {RoomId}", parsedRoomId).ConfigureAwait(false);
        _logger.LogInformation("User joined {RoomId} ({Name}) as {RoomUser}", parsedRoomId.Value, snapshot.Name.Value, displayName);
        return joinResult;
    }

    /// <summary>
    /// Appends and broadcasts an incremental Yjs update.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="updateBase64">The incremental Yjs update (base64).</param>
    [HubMethodName(HubContract.Methods.UpdateYjs)]
    public async Task UpdateYjsAsync(string roomId, string updateBase64)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        var appendResult = HubErrors.Invoke(() => _sessions.Append(parsedRoomId, new(Context.ConnectionId), updateBase64));
        _observers.RecordUpdate(parsedRoomId, updateBase64, appendResult.DocumentRevision.Value);

        // Once appended, the update belongs to the room even if its author disconnects.
        await BroadcastAfterCommitAsync(() => Clients.Group(parsedRoomId.Value)
            .SendAsync(HubContract.Events.YjsUpdated, updateBase64, appendResult.DocumentRevision.Value, appendResult.RoomVersion.Value, appendResult.Author.Value, CancellationToken.None),
            "Failed to broadcast Yjs update for {RoomId}", parsedRoomId).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the current document revision to an active room participant.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <returns>The latest accepted document revision.</returns>
    [HubMethodName(HubContract.Methods.GetDocumentRevision)]
    public long GetDocumentRevision(string roomId)
        => HubErrors.Invoke(() => _sessions.Revisions(ParseRoomIdOrThrow(roomId), new(Context.ConnectionId))).DocumentRevision;

    /// <summary>
    /// Returns all revisions from one atomic snapshot.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <returns>The current document, metadata, and presence revisions.</returns>
    [HubMethodName(HubContract.Methods.GetRoomRevisions)]
    public RoomRevisions GetRoomRevisions(string roomId)
    {
        var id = ParseRoomIdOrThrow(roomId);
        var revisions = HubErrors.Invoke(() => _sessions.Revisions(id, new(Context.ConnectionId)));
        var (count, revision) = _observers.Count(id);
        return new RoomRevisions(revisions.DocumentRevision, revisions.MetadataRevision, revisions.PresenceRevision)
        { ObserverCount = count, ObserverRevision = revision };
    }

    /// <summary>
    /// Returns an atomic document snapshot without repeating room registration.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <returns>The current checkpoint and update journal.</returns>
    [HubMethodName(HubContract.Methods.SyncYjs)]
    public JoinRoomResult SyncYjs(string roomId)
    {
        var id = ParseRoomIdOrThrow(roomId);
        return CreateSyncResult(id, HubErrors.Invoke(() => _sessions.Snapshot(id, new(Context.ConnectionId))));
    }

    /// <summary>
    /// Stores a compact Yjs checkpoint when it represents the latest document revision.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="stateBase64">The full Yjs document state (base64).</param>
    /// <param name="textSnapshot">The corresponding plain text snapshot.</param>
    /// <param name="basedOnRevision">The latest document revision contained in the checkpoint.</param>
    /// <returns>True when the checkpoint was accepted; otherwise false.</returns>
    [HubMethodName(HubContract.Methods.CheckpointYjs)]
    public async Task<bool> CheckpointYjsAsync(
        string roomId,
        string stateBase64,
        string textSnapshot,
        long basedOnRevision)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        var accepted = HubErrors.Invoke(() => _sessions.Checkpoint(parsedRoomId, new(Context.ConnectionId), stateBase64, textSnapshot, basedOnRevision)) == CheckpointOutcome.Accepted;
        if (!accepted)
        {
            _logger.LogDebug("Ignored stale Yjs checkpoint for {RoomId}: based on {BasedOnRevision}",
                parsedRoomId.Value, basedOnRevision);
        }
        if (accepted)
        {
            await BroadcastAfterCommitAsync(() => Clients.GroupExcept(parsedRoomId.Value, Context.ConnectionId)
                .SendAsync(HubContract.Events.YjsCheckpointed, basedOnRevision, CancellationToken.None),
                "Failed to broadcast Yjs checkpoint for {RoomId}", parsedRoomId).ConfigureAwait(false);
        }
        return accepted;
    }

    /// <summary>
    /// Sets the room language.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="language">The language to set.</param>
    [HubMethodName(HubContract.Methods.SetLanguage)]
    public async Task SetLanguageAsync(string roomId, string language)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        RoomLanguage normalized;
        try
        {
            normalized = new RoomLanguage(language);
        }
        catch (ArgumentException)
        {
            throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid language", legacyInput: true);
        }
        var changed = HubErrors.Invoke(() =>
        {
            try
            {
                return _sessions.ChangeLanguage(parsedRoomId, new(Context.ConnectionId), normalized);
            }
            catch (ArgumentException ex) when (ex is not ArgumentNullException)
            {
                throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid language", legacyInput: true);
            }
        });
        var newVersion = changed.RoomVersion.Value;
        var metadataRevision = changed.MetadataRevision;
        await BroadcastAfterCommitAsync(() => Clients.Group(parsedRoomId.Value)
            .SendAsync(HubContract.Events.LanguageUpdated, normalized.Value, newVersion, metadataRevision, CancellationToken.None),
            "Failed to broadcast language for {RoomId}", parsedRoomId).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the cursor position for the current user.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="position">The cursor position.</param>
    [HubMethodName(HubContract.Methods.UpdateCursor)]
    public async Task UpdateCursorAsync(string roomId, int position)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        if (position < 0)
        {
            throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid cursor position", legacyInput: true);
        }
        await BroadcastPresenceAsync(parsedRoomId, (id, user) => Clients.GroupExcept(id, Context.ConnectionId)
            .SendAsync(HubContract.Events.CursorUpdated, user.Value, position, Context.ConnectionAborted)).ConfigureAwait(false);
    }

    /// <summary>
    /// Broadcasts a transient whiteboard cursor in board coordinates; null hides it.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="x">The horizontal board coordinate.</param>
    /// <param name="y">The vertical board coordinate.</param>
    [HubMethodName(HubContract.Methods.UpdateBoardCursor)]
    public async Task UpdateBoardCursorAsync(string roomId, double? x, double? y)
    {
        var parsedRoomId = ParseRoomIdOrThrow(roomId);
        if (x.HasValue != y.HasValue ||
            (x is double horizontal && !double.IsFinite(horizontal)) ||
            (y is double vertical && !double.IsFinite(vertical)))
        {
            throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid board cursor position");
        }
        await BroadcastPresenceAsync(parsedRoomId, (id, user) => Clients.GroupExcept(id, Context.ConnectionId)
            .SendAsync(HubContract.Events.BoardCursorUpdated, user.Value, x, y, Context.ConnectionAborted)).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the selection state for the current user.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="isMultiLine">True if selection spans multiple lines; otherwise false.</param>
    [HubMethodName(HubContract.Methods.UpdateSelection)]
    public async Task UpdateSelectionAsync(string roomId, bool isMultiLine)
    {
        await BroadcastPresenceAsync(ParseRoomIdOrThrow(roomId), (id, user) => Clients.GroupExcept(id, Context.ConnectionId)
            .SendAsync(HubContract.Events.UserSelection, user.Value, isMultiLine, Context.ConnectionAborted)).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks a copy-to-clipboard action for the current user.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    [HubMethodName(HubContract.Methods.UpdateCopy)]
    public async Task UpdateCopyAsync(string roomId)
    {
        await BroadcastPresenceAsync(ParseRoomIdOrThrow(roomId), (id, user) => Clients.Group(id)
            .SendAsync(HubContract.Events.UserCopy, user.Value, Context.ConnectionAborted)).ConfigureAwait(false);
    }

    /// <summary>
    /// Leaves the specified room.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    [HubMethodName(HubContract.Methods.LeaveRoom)]
    public async Task LeaveRoomAsync(string roomId)
        => await RemoveFromRoomAsync(ParseRoomIdOrThrow(roomId).Value, new ConnectionId(Context.ConnectionId), notify: true).ConfigureAwait(false);

    /// <summary>
    /// Handles client disconnection.
    /// </summary>
    /// <param name="exception">The disconnect exception, if any.</param>
    public async override Task OnDisconnectedAsync(Exception? exception)
    {
        try
        {
            if (Context.GetActiveRoomId() is string roomId)
            {
                await RemoveFromRoomAsync(roomId, new ConnectionId(Context.ConnectionId), notify: true).ConfigureAwait(false);
            }
        }
        finally
        {
            await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
        }
    }

    private JoinRoomResult CreateSyncResult(RoomId roomId, ParticipantRoomSnapshot room)
    {
        var isAdmin = Context.GetHttpContext()?.RequestServices.GetRequiredService<IAdminUserManager>().IsAdmin() == true;
        var (count, revision) = _observers.Count(roomId);
        return JoinRoomResult.FromSnapshot(room) with
        {
            CreatedBy = isAdmin ? room.CreatedBy.DisplayName : null,
            ObserverCount = count,
            ObserverRevision = revision
        };
    }

    private async Task RemoveFromRoomAsync(string roomId, ConnectionId connectionId, bool notify)
    {
        if (!RoomId.TryParse(roomId, out var parsedRoomId))
        {
            return;
        }
        var wasActive = string.Equals(Context.GetActiveRoomId(), parsedRoomId.Value, StringComparison.Ordinal);
        if (wasActive)
        {
            Context.ClearActiveRoom();
        }
        var result = _sessions.Leave(parsedRoomId, connectionId);
        if (result is null)
        {
            return;
        }
        string? displayName = null;
        string[] usersSnapshot = [];
        if (result.Removed)
        {
            displayName = result.User.Value;
            usersSnapshot = [.. result.Users.Select(x => x.Value)];
        }
        if (notify && displayName is not null)
        {
            await BroadcastAfterCommitAsync(() => Clients.GroupExcept(parsedRoomId.Value, connectionId.Value)
                .SendAsync(HubContract.Events.UserLeft, displayName, usersSnapshot, result.PresenceRevision, CancellationToken.None),
                "Presence notification failed for {RoomId}", parsedRoomId).ConfigureAwait(false);
            _logger.LogInformation("User left {RoomId} as {RoomUser}", parsedRoomId.Value, displayName);
        }
        try
        {
            await Groups.RemoveFromGroupAsync(connectionId.Value, parsedRoomId.Value, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Keep cleanup context so disconnect can retry group removal.
            if (wasActive || result.Removed)
            {
                Context.SetActiveRoom(parsedRoomId.Value, displayName);
            }
            throw;
        }

    }

    private async Task BroadcastAfterCommitAsync(Func<Task> send, string operation, RoomId roomId)
    {
        try
        {
            await send().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
#pragma warning disable CA2254 // The caller supplies one of the existing constant log templates.
            _logger.LogWarning(ex, operation, roomId.Value);
#pragma warning restore CA2254
        }
    }

    private async Task BroadcastPresenceAsync(RoomId id, Func<string, RoomUser, Task> broadcast)
    {
        RoomUser user = default;
        if (HubErrors.Invoke(() => _sessions.TryGetParticipant(id, new(Context.ConnectionId), out user)))
        {
            await broadcast(id.Value, user).ConfigureAwait(false);
        }
    }

    private static RoomId ParseRoomIdOrThrow(string roomId)
        => RoomId.TryParse(roomId, out var parsedRoomId)
            ? parsedRoomId
            : throw HubErrors.Create(HubErrorCode.InvalidInput, "Invalid room id", legacyInput: true);

    private readonly IRoomSessionService _sessions;
    private readonly ILogger<RoomHub> _logger;
    private readonly IObserverUpdates _observers;
}
