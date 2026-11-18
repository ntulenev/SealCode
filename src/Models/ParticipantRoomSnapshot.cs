namespace Models;

/// <summary>Room metadata and a coherent document snapshot for a participant.</summary>
public sealed record ParticipantRoomSnapshot(RoomName Name, RoomKind Kind, AdminUser CreatedBy, RoomDocumentSyncState Document)
{
    /// <summary>Captures immutable metadata and the current document and presence revisions.</summary>
    public static ParticipantRoomSnapshot From(RoomState room)
    {
        ArgumentNullException.ThrowIfNull(room);
        return new(room.Name, room.Kind, room.CreatedBy, room.CreateYjsSyncState());
    }
}
