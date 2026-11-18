using Models;

namespace Abstractions;

/// <summary>
/// Defines higher-level room management operations.
/// </summary>
public interface IRoomManager
{
    /// <summary>Returns the administrator's delete permission, or null for a missing room.</summary>
    bool? CanDelete(RoomId roomId, AdminUser adminUser);

    /// <summary>
    /// Gets room snapshots for the specified admin user.
    /// </summary>
    /// <param name="adminUser">The current admin user.</param>
    /// <returns>The room views.</returns>
    RoomView[] GetRoomsSnapshot(AdminUser adminUser);

    /// <summary>
    /// Deletes a room with admin authorization checks.
    /// </summary>
    /// <param name="roomId">The room identifier.</param>
    /// <param name="adminUser">The current admin user.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The deletion result.</returns>
    Task<RoomDeletionResult> DeleteRoomAsync(RoomId roomId, AdminUser adminUser, CancellationToken cancellationToken);
}
