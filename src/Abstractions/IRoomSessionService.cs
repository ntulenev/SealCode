using Models;
using Models.Exceptions;

namespace Abstractions;

/// <summary>
/// Defines application operations for active room participants.
/// </summary>
public interface IRoomSessionService
{
    /// <summary>Joins the room, subscribes the transport, and captures all edits through subscription.</summary>
    Task<ParticipantRoomSnapshot> JoinAsync(RoomId roomId, ConnectionId connection, RoomUser user, Func<Task> subscribe);

    /// <summary>Leaves a room and returns its resulting presence, or null if the room was deleted.</summary>
    RoomLeaveResult? Leave(RoomId roomId, ConnectionId connection);

    /// <summary>Reads a coherent snapshot for a current participant.</summary>
    ParticipantRoomSnapshot Snapshot(RoomId roomId, ConnectionId connection);

    /// <summary>Reads the lightweight revisions for a current participant.</summary>
    RoomRevisions Revisions(RoomId roomId, ConnectionId connection);

    /// <summary>Returns the display name for presence broadcasts.</summary>
    bool TryGetParticipant(RoomId roomId, ConnectionId connection, out RoomUser user);

    /// <summary>
    /// Validates, decodes and appends a Base64 document update.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="connection">The participant connection identifier.</param>
    /// <param name="updateBase64">The encoded update.</param>
    /// <returns>The assigned document revision and room version.</returns>
    /// <exception cref="RoomNotFoundException">The room is missing or closed.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller is not a participant.</exception>
    /// <exception cref="ArgumentException">The payload is invalid.</exception>
    /// <exception cref="RoomLimitException">A resource budget was exceeded.</exception>
    RoomSessionAppendResult Append(RoomId roomId, ConnectionId connection, string updateBase64);

    /// <summary>
    /// Validates and stores a checkpoint of the latest document revision.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="connection">The participant connection identifier.</param>
    /// <param name="stateBase64">The encoded document state.</param>
    /// <param name="textSnapshot">The corresponding plain text.</param>
    /// <param name="basedOnRevision">The revision contained in the checkpoint.</param>
    /// <returns>Whether the checkpoint was accepted or stale.</returns>
    /// <exception cref="RoomNotFoundException">The room is missing or closed.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller is not a participant.</exception>
    /// <exception cref="ArgumentException">The payload or revision is invalid.</exception>
    /// <exception cref="RoomLimitException">A resource budget was exceeded.</exception>
    CheckpointOutcome Checkpoint(RoomId roomId, ConnectionId connection, string stateBase64, string? textSnapshot, long basedOnRevision);

    /// <summary>
    /// Changes the language and captures its assigned metadata revision atomically.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="connection">The participant connection identifier.</param>
    /// <param name="language">The new room language.</param>
    /// <returns>The room version and language metadata revision.</returns>
    /// <exception cref="ArgumentException">Thrown when the language is not allowed.</exception>
    /// <exception cref="RoomNotFoundException">Thrown when the room is closed.</exception>
    /// <exception cref="UnauthorizedAccessException">Thrown when the connection is not a participant.</exception>
    RoomLanguageChangeResult ChangeLanguage(
        RoomId roomId,
        ConnectionId connection,
        RoomLanguage language);
}
