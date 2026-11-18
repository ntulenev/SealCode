namespace Abstractions;

/// <summary>Statistics storage and retention for the configured provider.</summary>
public interface IUsageStatisticsRepository : IUsageEventWriter, IUsageReports, IUsageRetention;
