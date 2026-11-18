using Models;

namespace Abstractions;

/// <summary>Records administrator activity.</summary>
public interface IUsageEventWriter
{
    /// <summary>Upserts an account and records a successful authentication.</summary>
    /// <param name="user">The authenticated account, excluding credentials.</param>
    /// <param name="provider">The authentication method: password, google or mcp.</param>
    /// <param name="cancellationToken">Cancels the transaction before commit.</param>
    /// <returns>A task completing after the account and event have been committed.</returns>
    Task RecordLoginAsync(AdminUser user, string provider, CancellationToken cancellationToken);

    /// <summary>Upserts the creator and records a newly created room.</summary>
    /// <param name="room">The newly created room whose metadata is recorded.</param>
    /// <param name="cancellationToken">Cancels the transaction before commit.</param>
    /// <returns>A task completing after the creator and event have been committed.</returns>
    Task RecordRoomAsync(RoomCreatedEvent room, CancellationToken cancellationToken);
}
