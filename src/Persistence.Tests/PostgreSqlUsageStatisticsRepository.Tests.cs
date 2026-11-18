using Models;

using Npgsql;

using Persistence.Statistics;

namespace Persistence.Tests;

public sealed class PostgreSqlUsageStatisticsRepositoryTests
{
    [StatisticsDatabaseFact]
    public async Task SharedDatabaseKeepsSnippetsWhenStatisticsAreDeletedAsync()
    {
        await WithDatabaseAsync(async source =>
        {
            var snippets = new Snippets.PostgreSqlSnippetRepository(source);
            var statistics = new PostgreSqlUsageStatisticsRepository(() => source);
            await ExecuteAsync(source, """
                INSERT INTO snippets.categories(language, title) VALUES ('sql', 'SQL');
                INSERT INTO snippets.questions(language, number, topic, description, markdown)
                VALUES ('sql', 1, 'Shared database', 'Coverage', 'SELECT 1;');
                """);
            await statistics.RecordLoginAsync(new AdminUser("Shared"), "password", CancellationToken.None);
            await ExecuteAsync(source, "UPDATE statistics.events SET occurred_at = '2020-01-01T00:00:00Z'");
            Assert.Equal(1, await statistics.DeleteBeforeAsync(DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None));
            var library = await snippets.LoadAsync(CancellationToken.None);
            Assert.Equal("Shared database", Assert.Single(Assert.Single(library.Categories).Questions).Topic);
            Assert.Equal(0, (await statistics.ReadAsync(new UsageStatisticsQuery(), CancellationToken.None))
                .EventsCount);
        });
    }

    [StatisticsDatabaseFact]
    public async Task BoundedReportsApplyFiltersSortingAndPaginationBeforeReturningRowsAsync()
    {
        await WithDatabaseAsync(async source =>
        {
            var repository = new PostgreSqlUsageStatisticsRepository(() => source);
            await repository.RecordLoginAsync(new AdminUser("Alpha"), "password", CancellationToken.None);
            await repository.RecordLoginAsync(new AdminUser("Alpha"), "google", CancellationToken.None);
            await repository.RecordLoginAsync(new AdminUser("Beta"), "mcp", CancellationToken.None);
            await repository.RecordLoginAsync(new AdminUser("Outside"), "password", CancellationToken.None);
            foreach (var (owner, name, language, kind) in new[]
            {
                ("Alpha", "C# interview", "csharp", RoomKind.Code),
                ("Alpha", "Design canvas", "plaintext", RoomKind.Whiteboard),
                ("Beta", "SQL interview", "sql", RoomKind.Code)
            })
            {
                await repository.RecordRoomAsync(new RoomCreatedEvent(RoomId.New(), new RoomName(name), new RoomLanguage(language),
                    new AdminUser(owner), kind, DateTimeOffset.UtcNow), CancellationToken.None);
            }
            await ExecuteAsync(source, """
                UPDATE statistics.events SET occurred_at = '2020-01-02T00:00:00Z';
                UPDATE statistics.events SET occurred_at = '2020-01-01T23:59:59Z' WHERE provider = 'password' AND user_id = 'ALPHA';
                UPDATE statistics.events SET occurred_at = '2020-01-04T00:00:00Z' WHERE user_id = 'OUTSIDE';
                """);
            var query = new UsageStatisticsQuery(new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2020, 1, 4, 0, 0, 0, TimeSpan.Zero))
            { SortBy = "rooms", Limit = 1 };
            var report = await repository.ReadAsync(query, CancellationToken.None);
            Assert.Equal(2, report.Logins);
            Assert.Equal(3, report.Rooms);
            Assert.Equal(2, report.UsersCount);
            Assert.Equal("ALPHA", Assert.Single(report.Users).Id);
            var second = await repository.ReadAsync(query with { Offset = 1 }, CancellationToken.None);
            Assert.Equal("BETA", Assert.Single(second.Users).Id);
            var ascending = await repository.ReadAsync(query with { Descending = false }, CancellationToken.None);
            Assert.Equal("BETA", ascending.Users[0].Id);
            var search = await repository.ReadAsync(query with { Search = "sQl" }, CancellationToken.None);
            Assert.Equal(1, search.Rooms);
            Assert.Equal(0, search.Logins);
            foreach (var filtered in new[] { query with { Kind = "whiteboard" }, query with { Language = "csharp" } })
            {
                Assert.Equal(1, (await repository.ReadAsync(filtered, CancellationToken.None)).Rooms);
            }
            var authentication = await repository.ReadAsync(query with { Provider = "mcp" }, CancellationToken.None);
            Assert.Equal(1, authentication.Logins);
            Assert.Equal(0, authentication.Rooms);
            var events = await repository.ReadAsync(query with { UserId = "ALPHA", EventType = "room", SortBy = "room", Descending = false, Limit = 100 }, CancellationToken.None);
            Assert.Equal(["C# interview", "Design canvas"], events.Events.Select(value => value.RoomName));
            var kinds = await repository.ReadAsync(query with { BreakdownSortBy = "kind", BreakdownDescending = true }, CancellationToken.None);
            Assert.Equal("whiteboard", kinds.Breakdown[0].Kind);
        });
    }

    [Fact]
    public async Task InvalidQueryIsRejectedBeforeAConnectionIsOpenedAsync()
    {
        var repository = new PostgreSqlUsageStatisticsRepository(() => throw new InvalidOperationException("Must not connect"));
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.ReadAsync(new UsageStatisticsQuery { Limit = 101 }, CancellationToken.None));
    }

    [StatisticsDatabaseFact]
    public async Task AccountsEventsReportsPagingAndStrictRetentionWorkAsync()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SEALCODE_STATISTICS_ISOLATED_TEST_CONNECTION"));
        await using var admin = NpgsqlDataSource.Create(settings.ConnectionString);
        var database = "sealcode_statistics_test_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(admin, $"CREATE DATABASE {database}");
        try
        {
            settings.Database = database;
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "StatisticsMigrations", "001_usage_statistics.sql"));
            await ExecuteAsync(source, migration);
            await ExecuteAsync(source, migration);
            var repository = new PostgreSqlUsageStatisticsRepository(() => source);
            var empty = await repository.ReadAsync(new UsageStatisticsQuery(userId: null, offset: 0), CancellationToken.None);
            Assert.Equal(0, empty.Logins);
            await Task.WhenAll(Enumerable.Range(0, 12).Select(index => repository.RecordLoginAsync(
                new AdminUser(index % 2 == 0 ? "Admin" : "admin"), "password", CancellationToken.None)));
            await repository.RecordLoginAsync(new AdminUser("google:Case", displayName: "user@example.org"), "google", CancellationToken.None);
            await repository.RecordLoginAsync(new AdminUser("google:case", displayName: "other@example.org"), "google", CancellationToken.None);
            foreach (var kind in new[] { RoomKind.Code, RoomKind.Whiteboard })
            {
                var room = new RoomState(RoomId.New(), new RoomName("<script>room</script>"), new RoomLanguage("csharp"),
                    new RoomText(""), new RoomVersion(1), DateTimeOffset.UtcNow, new AdminUser("ADMIN"), kind: kind);
                await repository.RecordRoomAsync(RoomCreatedEvent.From(room), CancellationToken.None);
            }
            var report = await repository.ReadAsync(new UsageStatisticsQuery(userId: null, offset: 0), CancellationToken.None);
            Assert.Equal(14, report.Logins);
            Assert.Equal(2, report.Rooms);
            Assert.Equal(3, report.UsersCount);
            Assert.Equal(2, report.Breakdown.Count);
            var detail = await repository.ReadAsync(new UsageStatisticsQuery(userId: "ADMIN", offset: 0), CancellationToken.None);
            Assert.Equal(14, detail.EventsCount);
            Assert.Equal(12, detail.Logins);
            Assert.Empty((await repository.ReadAsync(new UsageStatisticsQuery(userId: "ADMIN", offset: 50), CancellationToken.None)).Events);
            Assert.Empty((await repository.ReadAsync(new UsageStatisticsQuery(userId: null, offset: 50), CancellationToken.None)).Users);
            Assert.Equal(0, (await repository.ReadAsync(new UsageStatisticsQuery(userId: "missing", offset: 0), CancellationToken.None)).EventsCount);
            await ExecuteAsync(source, "UPDATE statistics.events SET occurred_at = '2020-01-01T00:00:00Z'; UPDATE statistics.events SET occurred_at = '2020-01-02T00:00:00Z' WHERE event_type = 'room';");
            var cutoff = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero);
            Assert.Equal(14, await repository.DeleteBeforeAsync(cutoff, CancellationToken.None));
            var retained = await repository.ReadAsync(new UsageStatisticsQuery(cutoff.AddDays(-2), cutoff.AddDays(1)), CancellationToken.None);
            Assert.Equal(0, retained.Logins);
            Assert.Equal(2, retained.Rooms);
            Assert.Equal(1, retained.UsersCount);
            Assert.Equal(2, await repository.DeleteBeforeAsync(cutoff.AddDays(1), CancellationToken.None));
            Assert.Equal(0, (await repository.ReadAsync(new UsageStatisticsQuery(userId: null, offset: 0), CancellationToken.None)).EventsCount);
            await using var accounts = source.CreateCommand("SELECT count(*) FROM statistics.admin_accounts");
            Assert.Equal(0L, await accounts.ExecuteScalarAsync());
        }
        finally
        {
            await ExecuteAsync(admin, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    [StatisticsDatabaseFact]
    public async Task MetadataPagingRollbackCancellationAndRecreatedAccountsWorkAsync()
    {
        await WithDatabaseAsync(async source =>
        {
            var repository = new PostgreSqlUsageStatisticsRepository(() => source);
            var user = new AdminUser("History");
            for (var index = 0; index < 55; index++)
            {
                await repository.RecordLoginAsync(user, "password", CancellationToken.None);
            }
            var room = new RoomState(RoomId.New(), new RoomName("<script>room</script>"), new RoomLanguage("csharp"),
                new RoomText("Private code must not be stored"), new RoomVersion(1), DateTimeOffset.UtcNow, user);
            await repository.RecordRoomAsync(RoomCreatedEvent.From(room), CancellationToken.None);
            await ExecuteAsync(source, "UPDATE statistics.events SET occurred_at = '2020-01-01T00:00:00Z'");
            // A fresh repository reads durable history; timestamp ties use descending event identifiers.
            var reopened = new PostgreSqlUsageStatisticsRepository(() => source);
            var first = (await reopened.ReadAsync(new UsageStatisticsQuery(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero), "HISTORY"), CancellationToken.None)).Events;
            var second = (await reopened.ReadAsync(new UsageStatisticsQuery(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero), "HISTORY", 50), CancellationToken.None)).Events;
            Assert.Equal(50, first.Count);
            Assert.Equal(6, second.Count);
            Assert.Equal(56, first[0].Id);
            Assert.Equal(6, second[0].Id);
            Assert.Equal(room.RoomId.Value, first[0].RoomId);
            Assert.Equal("<script>room</script>", first[0].RoomName);
            Assert.Equal("csharp", first[0].Language);
            Assert.DoesNotContain("Private code", System.Text.Json.JsonSerializer.Serialize(first), StringComparison.Ordinal);
            Assert.Equal(0, (await reopened.ReadAsync(new UsageStatisticsQuery(userId: "' OR true --", offset: 0), CancellationToken.None)).EventsCount);

            await ExecuteAsync(source, "ALTER TABLE statistics.events ADD CONSTRAINT reject_test_provider CHECK (provider IS DISTINCT FROM 'reject')");
            _ = await Assert.ThrowsAsync<PostgresException>(() => repository.RecordLoginAsync(new AdminUser("Rejected"), "reject", CancellationToken.None));
            await using var orphan = source.CreateCommand("SELECT count(*) FROM statistics.admin_accounts WHERE id = 'REJECTED'");
            Assert.Equal(0L, await orphan.ExecuteScalarAsync());
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.RecordLoginAsync(new AdminUser("Canceled"), "password", cancellation.Token));
            Assert.Equal(56, await repository.DeleteBeforeAsync(DateTimeOffset.UtcNow, CancellationToken.None));
            await repository.RecordLoginAsync(user, "password", CancellationToken.None);
            var recreated = await repository.ReadAsync(new UsageStatisticsQuery(userId: "HISTORY", offset: 0), CancellationToken.None);
            Assert.Equal(1, recreated.Logins);
            Assert.Equal(1, recreated.UsersCount);
            _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.ReadAsync(new UsageStatisticsQuery(userId: null, offset: -1), CancellationToken.None));
        });
    }

    [StatisticsDatabaseFact]
    public async Task UserPagesHaveNoDuplicatesAndContainTheRemainingAccountsAsync()
    {
        await WithDatabaseAsync(async source =>
        {
            var repository = new PostgreSqlUsageStatisticsRepository(() => source);
            await Task.WhenAll(Enumerable.Range(0, 55).Select(index => repository.RecordLoginAsync(
                new AdminUser($"User-{index:D2}"), "password", CancellationToken.None)));
            await ExecuteAsync(source, "UPDATE statistics.events SET occurred_at = '2020-01-01T00:00:00Z'");
            var first = await repository.ReadAsync(new UsageStatisticsQuery(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero)), CancellationToken.None);
            var second = await repository.ReadAsync(new UsageStatisticsQuery(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero), offset: 50), CancellationToken.None);
            Assert.Equal(55, first.UsersCount);
            Assert.Equal(50, first.Users.Count);
            Assert.Equal(5, second.Users.Count);
            var identifiers = first.Users.Concat(second.Users)
                .Select(user => user.Id).ToArray();
            Assert.Equal(55, identifiers.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("USER-00", identifiers[0]);
            Assert.Equal("USER-54", identifiers[^1]);
        });
    }

    [StatisticsDatabaseFact]
    public async Task ConcurrentPruningAndAccountUpsertsPreserveNewEventsAsync()
    {
        await WithDatabaseAsync(async source =>
        {
            var repository = new PostgreSqlUsageStatisticsRepository(() => source);
            var writes = Enumerable.Range(0, 20).Select(_ => repository.RecordLoginAsync(new AdminUser("Concurrent"), "mcp", CancellationToken.None));
            await Task.WhenAll(writes.Append(repository.DeleteBeforeAsync(DateTimeOffset.UnixEpoch, CancellationToken.None)));
            var report = await repository.ReadAsync(new UsageStatisticsQuery(userId: "CONCURRENT", offset: 0), CancellationToken.None);
            Assert.Equal(20, report.Logins);
            Assert.Equal(1, report.UsersCount);
        });
    }

    [Fact]
    public void RepositoryRequiresAConnectionPoolResolver()
        => Assert.Throws<ArgumentNullException>(() => new PostgreSqlUsageStatisticsRepository(null!));

    private static async Task WithDatabaseAsync(Func<NpgsqlDataSource, Task> test)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SEALCODE_STATISTICS_ISOLATED_TEST_CONNECTION"));
        await using var admin = NpgsqlDataSource.Create(settings.ConnectionString);
        var database = "sealcode_statistics_test_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(admin, $"CREATE DATABASE {database}");
        try
        {
            settings.Database = database;
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            await ExecuteAsync(source, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "StatisticsMigrations", "001_usage_statistics.sql")));
            foreach (var name in new[] { "001_create_snippets.sql", "002_question_steps.sql" })
            {
                await ExecuteAsync(source, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", name)));
            }
            await test(source);
        }
        finally
        {
            await ExecuteAsync(admin, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        _ = await command.ExecuteNonQueryAsync();
    }

    private sealed class StatisticsDatabaseFactAttribute : FactAttribute
    {
        public StatisticsDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SEALCODE_STATISTICS_ISOLATED_TEST_CONNECTION")))
            {
                Skip = "Set SEALCODE_STATISTICS_ISOLATED_TEST_CONNECTION to a disposable PostgreSQL test server.";
            }
        }
    }
}
