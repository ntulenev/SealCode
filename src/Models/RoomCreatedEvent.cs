namespace Models;

/// <summary>Immutable activity recorded when a room is created.</summary>
public sealed record RoomCreatedEvent(RoomId RoomId, RoomName Name, RoomLanguage Language,
    AdminUser CreatedBy, RoomKind Kind, DateTimeOffset OccurredAtUtc)
{
    /// <summary>Captures creation metadata before the room becomes visible.</summary>
    public static RoomCreatedEvent From(RoomState room)
    {
        ArgumentNullException.ThrowIfNull(room);
        return new(room.RoomId, room.Name, room.Language, room.CreatedBy, room.Kind, room.LastUpdatedUtc);
    }
}
