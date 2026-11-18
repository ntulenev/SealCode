using Models;

namespace Abstractions;

/// <summary>Queries bounded usage reports.</summary>
public interface IUsageReports
{
    /// <summary>Gets whether statistics are enabled by a dedicated database connection.</summary>
    bool Enabled { get; }

    /// <summary>Reads totals, workspace breakdown and a page of accounts or account events.</summary>
    /// <param name="query">A UTC period of at most 31 days, filters, sorting and bounded pagination.</param>
    /// <param name="cancellationToken">Cancels the database read.</param>
    /// <returns>Totals, room breakdown, and the requested page of users or events.</returns>
    /// <exception cref="ArgumentException">The query violates a report limit.</exception>
    Task<UsageReport> ReadAsync(UsageStatisticsQuery query, CancellationToken cancellationToken);
}
