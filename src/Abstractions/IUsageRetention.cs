namespace Abstractions;

/// <summary>Removes usage history under the administrator retention policy.</summary>
public interface IUsageRetention
{
    /// <summary>Deletes events strictly before the UTC cutoff and removes orphaned accounts.</summary>
    /// <param name="before">The exclusive cutoff, converted to UTC before deletion.</param>
    /// <param name="cancellationToken">Cancels the transaction before commit.</param>
    /// <returns>The number of deleted events, excluding deleted account records.</returns>
    Task<int> DeleteBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken);
}
