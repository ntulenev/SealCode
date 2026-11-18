using Abstractions;

using Microsoft.Extensions.Options;

using Models;
using Models.Configuration;
using Models.Exceptions;

namespace Logic;

/// <summary>
/// Coordinates participant application scenarios independently of SignalR.
/// </summary>
public sealed class RoomSessionService : IRoomSessionService
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RoomSessionService"/> class.
    /// </summary>
    /// <param name="rooms">The room manager.</param>
    /// <param name="languages">The language validator.</param>
    /// <param name="settings">The configured participant capacity.</param>
    /// <param name="timeProvider">The clock for document and metadata mutations.</param>
    /// <exception cref="ArgumentNullException">Thrown when a dependency is null.</exception>
    public RoomSessionService(IRoomRegistry rooms, ILanguageValidator languages, IOptions<ApplicationConfiguration> settings,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(languages);

        _timeProvider = timeProvider ?? TimeProvider.System;
        ArgumentNullException.ThrowIfNull(settings);
        _maxUsers = settings.Value.MaxUsersPerRoom;
        _rooms = rooms;
        _languages = languages;
    }

    /// <inheritdoc />
    public async Task<ParticipantRoomSnapshot> JoinAsync(RoomId roomId, ConnectionId connection, RoomUser user, Func<Task> subscribe)
    {
        ArgumentNullException.ThrowIfNull(subscribe);
        var room = GetRoom(roomId);
        var added = room.AddUser(connection, user, _maxUsers);
        try
        {
            await subscribe().ConfigureAwait(false);
            return ParticipantRoomSnapshot.From(room);
        }
        catch
        {
            if (added)
            {
                _ = room.Leave(connection);
            }
            throw;
        }
    }

    /// <inheritdoc />
    public RoomLeaveResult? Leave(RoomId roomId, ConnectionId connection)
        => _rooms.TryGetRoom(roomId, out var room) ? room.Leave(connection) : null;

    /// <inheritdoc />
    public ParticipantRoomSnapshot Snapshot(RoomId roomId, ConnectionId connection)
        => ParticipantRoomSnapshot.From(GetParticipant(roomId, connection, out _));

    /// <inheritdoc />
    public RoomRevisions Revisions(RoomId roomId, ConnectionId connection)
        => GetParticipant(roomId, connection, out _).GetRevisions();

    /// <inheritdoc />
    public bool TryGetParticipant(RoomId roomId, ConnectionId connection, out RoomUser user)
        => GetRoom(roomId).TryGetRoomUser(connection, out user);

    private RoomState GetRoom(RoomId roomId)
        => _rooms.TryGetRoom(roomId, out var room) ? room : throw new RoomNotFoundException();

    private RoomState GetParticipant(RoomId roomId, ConnectionId connection, out RoomUser user)
    {
        var room = GetRoom(roomId);
        if (!room.TryGetRoomUser(connection, out user))
        {
            throw new UnauthorizedAccessException("Join the room before changing it");
        }
        return room;
    }

    /// <inheritdoc />
    public RoomSessionAppendResult Append(RoomId roomId, ConnectionId connection, string updateBase64)
    {
        if (string.IsNullOrWhiteSpace(updateBase64))
        {
            throw new ArgumentException("Update payload required");
        }
        var room = GetParticipant(roomId, connection, out var author);
        if (updateBase64.Length > room.Limits.MaxEncodedUpdateBytes)
        {
            throw new RoomLimitException("UpdateTooLarge");
        }
        var update = Decode(updateBase64);
        var result = room.Append(connection, update, _timeProvider.GetUtcNow());
        return new RoomSessionAppendResult(result.DocumentRevision, result.RoomVersion, author);
    }

    /// <inheritdoc />
    public CheckpointOutcome Checkpoint(RoomId roomId, ConnectionId connection, string stateBase64, string? textSnapshot, long basedOnRevision)
    {
        RoomDocumentRevision revision;
        try
        {
            revision = new(basedOnRevision);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException("Invalid document revision");
        }
        if (string.IsNullOrWhiteSpace(stateBase64))
        {
            throw new ArgumentException("State payload required");
        }
        var room = GetParticipant(roomId, connection, out _);
        if (stateBase64.Length > room.Limits.MaxEncodedCheckpointBytes
            || (textSnapshot?.Length ?? 0) > room.Limits.MaxSnapshotCharacters)
        {
            throw new RoomLimitException("CheckpointTooLarge");
        }
        if (revision != room.DocumentRevision)
        {
            return CheckpointOutcome.Stale;
        }
        var state = Decode(stateBase64);
        return room.Checkpoint(connection, revision, state, new RoomText(textSnapshot ?? string.Empty), _timeProvider.GetUtcNow())
            ? CheckpointOutcome.Accepted : CheckpointOutcome.Stale;
    }

    /// <inheritdoc />
    public RoomLanguageChangeResult ChangeLanguage(
        RoomId roomId,
        ConnectionId connection,
        RoomLanguage language)
    {
        var room = GetParticipant(roomId, connection, out _);
        return room.ChangeLanguage(connection, language, _timeProvider.GetUtcNow(), _languages);
    }

    private static byte[] Decode(string payload)
    {
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            throw new ArgumentException("Invalid Yjs payload");
        }
    }

    private readonly TimeProvider _timeProvider;
    private readonly int _maxUsers;
    private readonly IRoomRegistry _rooms;
    private readonly ILanguageValidator _languages;
}
