using Abstractions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Models;
using Models.Configuration;

using Moq;

using Npgsql;

using Persistence.Snippets;
using Persistence.Statistics;

using SealCode.Hosting;

namespace SealCode.Tests;

public sealed class UsageStatisticsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingSharedConnectionDisablesAccountingWithoutResolvingAnyDatabase(string? connection)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SealCode"] = connection
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSealCodeStatistics();
        using var provider = services.BuildServiceProvider();
        Assert.IsType<DisabledUsageStatisticsRepository>(provider.GetRequiredService<IUsageStatisticsRepository>());
        Assert.False(provider.GetRequiredService<IUsageStatisticsRepository>().Enabled);
    }

    [Fact]
    public async Task DisabledAccountingDoesNotStoreEventsAndRejectsReportOperations()
    {
        var statistics = new DisabledUsageStatisticsRepository();
        await statistics.RecordLoginAsync(new AdminUser("Admin"), "password", CancellationToken.None);
        await statistics.RecordRoomAsync(RoomCreatedEvent.From(Room(RoomKind.Code)), CancellationToken.None);
        Assert.False(statistics.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => statistics.ReadAsync(new UsageStatisticsQuery(), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => statistics.DeleteBeforeAsync(DateTimeOffset.UtcNow, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => statistics.RecordRoomAsync(null!, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => statistics.RecordLoginAsync(new AdminUser("Admin"), "password", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => statistics.RecordRoomAsync(RoomCreatedEvent.From(Room(RoomKind.Code)), cancellation.Token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingSharedConnectionReportsTheNewSetting(string? connection)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:SealCode"] = connection }).Build());
        services.AddSealCodeStatistics();
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<NpgsqlDataSource>);
        Assert.Contains("ConnectionStrings:SealCode", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothFeaturesShareOneLazyPoolRegardlessOfRegistrationOrder(bool snippetsFirst)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:SealCode"] = "Host=localhost;Database=sealcode" }).Build());
        services.AddSingleton(Options.Create(new ApplicationConfiguration
        {
            AdminUsers = [],
            Languages = ["csharp"],
            Snippets = new() { Enabled = true, Provider = "PostgreSql" }
        }));
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(value => value.ContentRootPath).Returns(Path.GetTempPath());
        if (snippetsFirst)
        {
            services.AddSealCodeSnippets(environment.Object);
            services.AddSealCodeStatistics();
        }
        else
        {
            services.AddSealCodeStatistics();
            services.AddSealCodeSnippets(environment.Object);
        }
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(NpgsqlDataSource));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgreSqlSnippetRepository>(provider.GetRequiredService<ISnippetRepository>());
        Assert.IsType<PostgreSqlUsageStatisticsRepository>(provider.GetRequiredService<IUsageStatisticsRepository>());
        var pool = provider.GetRequiredService<NpgsqlDataSource>();
        Assert.Contains("Database=sealcode", pool.ConnectionString, StringComparison.Ordinal);
        Assert.Same(pool, provider.GetRequiredService<NpgsqlDataSource>());
    }

    [Theory]
    [InlineData(RoomKind.Code, false)]
    [InlineData(RoomKind.Whiteboard, false)]
    [InlineData(RoomKind.Code, true)]
    public async Task PendingCreationReservesCapacityAndIsInvisibleUntilRecorded(RoomKind kind, bool fail)
    {
        var registry = new Logic.RoomRegistry(Microsoft.Extensions.Logging.Abstractions.NullLogger<Logic.RoomRegistry>.Instance,
            Options.Create(new ApplicationConfiguration { AdminUsers = [], Languages = [], Limits = new RoomLimits { MaxRooms = 1 } }));
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statistics = new Mock<IUsageStatisticsRepository>();
        RoomId recordedId = default;
        statistics.Setup(writer => writer.RecordRoomAsync(It.IsAny<RoomCreatedEvent>(), CancellationToken.None))
            .Returns((RoomCreatedEvent room, CancellationToken _) => { recordedId = room.RoomId; return pending.Task; });
        var creator = new TrackedRoomCreator(registry, statistics.Object);
        var spec = Room(kind);
        var creation = creator.CreateAsync(spec.Name, spec.Language, spec.CreatedBy, kind, CancellationToken.None);
        Assert.Empty(registry.GetRoomsSnapshot());
        Assert.False(registry.TryGetRoom(recordedId, out _));
        Assert.Throws<Models.Exceptions.RoomLimitException>(() => registry.CreateRoom(spec.Name, spec.Language, spec.CreatedBy));
        if (fail)
        {
            pending.SetCanceled();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => creation);
            Assert.Empty(registry.GetRoomsSnapshot());
            Assert.NotNull(registry.CreateRoom(spec.Name, spec.Language, spec.CreatedBy));
        }
        else
        {
            pending.SetResult();
            var published = await creation;
            Assert.Equal(recordedId, published.RoomId);
            Assert.Same(published, Assert.Single(registry.GetRoomsSnapshot()));
        }
    }

    private static RoomState Room(RoomKind kind)
        => new(RoomId.New(), new RoomName("Tracked room"), new RoomLanguage(kind == RoomKind.Code ? "csharp" : "plaintext"),
            new RoomText(""), new RoomVersion(1), DateTimeOffset.UtcNow, new AdminUser("Admin"), kind: kind);
}
