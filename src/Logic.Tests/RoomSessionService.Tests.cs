using Abstractions;

using Microsoft.Extensions.Time.Testing;

using Microsoft.Extensions.Options;

using Models;
using Models.Configuration;
using Models.Exceptions;

using Moq;

namespace Logic.Tests;

public sealed class RoomSessionServiceTests
{
    [Fact]
    public void EncodedLengthIsCheckedBeforeDecoding()
    {
        var (room, service) = Create();
        Assert.Throws<RoomLimitException>(() => service.Append(room.RoomId, _connection, "!!!!!"));
        Assert.Throws<RoomLimitException>(() => service.Checkpoint(room.RoomId, _connection, "!!!!!", "", 0));
        Assert.Equal(0, room.DocumentRevision.Value);
    }

    [Fact]
    public void InvalidBase64IsAnArgumentError()
    {
        var (room, service) = Create();
        Assert.Equal("Invalid Yjs payload", Assert.Throws<ArgumentException>(() => service.Append(room.RoomId, _connection, "!")).Message);
        Assert.Equal("Invalid Yjs payload", Assert.Throws<ArgumentException>(() => service.Checkpoint(room.RoomId, _connection, "!", "", 0)).Message);
    }

    [Fact]
    public void StaleCheckpointIsRejectedWithoutDecoding()
    {
        var (room, service) = Create();
        _ = service.Append(room.RoomId, _connection, "AQ==");
        Assert.Equal(CheckpointOutcome.Stale, service.Checkpoint(room.RoomId, _connection, "!", "", 0));
        Assert.Equal(1, room.JournalCount);
    }

    [Fact]
    public void AcceptedUpdatesAndCheckpointsPreserveDocumentState()
    {
        var (room, service) = Create();
        var append = service.Append(room.RoomId, _connection, "AQ==");
        Assert.Equal(1, append.DocumentRevision.Value);
        Assert.Equal(CheckpointOutcome.Accepted, service.Checkpoint(room.RoomId, _connection, "Ag==", "text", 1));
        Assert.Equal("text", room.Text.Value);
        Assert.Equal(new byte[] { 2 }, room.YjsState);
        Assert.Equal(0, room.JournalCount);
    }

    [Fact]
    public void TryGetParticipantDistinguishesNonMemberFromMissingRoom()
    {
        var (room, service) = Create();
        Assert.False(service.TryGetParticipant(room.RoomId, new("outsider"), out _));
        Assert.True(service.TryGetParticipant(room.RoomId, _connection, out var user));
        Assert.Equal("Alice", user.Value);
        var manager = new Mock<IRoomRegistry>();
        var missing = new RoomSessionService(manager.Object, Mock.Of<ILanguageValidator>(), Settings(), _clock);
        Assert.Throws<RoomNotFoundException>(() => missing.TryGetParticipant(RoomId.New(), _connection, out _));
    }

    [Fact]
    public void MutationsUseTheInjectedClock()
    {
        var (room, service) = Create();
        _clock.Advance(TimeSpan.FromHours(1));
        _ = service.Append(room.RoomId, _connection, "AQ==");
        Assert.Equal(_clock.GetUtcNow(), room.LastUpdatedUtc);
        _clock.Advance(TimeSpan.FromHours(1));
        _ = service.Checkpoint(room.RoomId, _connection, "Ag==", "text", 1);
        Assert.Equal(_clock.GetUtcNow(), room.LastUpdatedUtc);
    }

    private (RoomState Room, RoomSessionService Service) Create()
    {
        var room = new RoomState(RoomId.New(), new("Room"), new("csharp"), new(""), new(1), DateTimeOffset.UnixEpoch,
            new("admin"), limits: new RoomLimits { MaxEncodedUpdateBytes = 4, MaxEncodedCheckpointBytes = 4, MaxSnapshotCharacters = 10 });
        room.AddUser(_connection, new("Alice"), 5);
        var manager = new Mock<IRoomRegistry>(MockBehavior.Strict);
        manager.Setup(value => value.TryGetRoom(room.RoomId, out room)).Returns(true);
        return (room, new RoomSessionService(manager.Object, Mock.Of<ILanguageValidator>(), Settings(), _clock));
    }

    private static IOptions<ApplicationConfiguration> Settings(int maxUsers = 5)
        => Options.Create(new ApplicationConfiguration { AdminUsers = [], Languages = [], MaxUsersPerRoom = maxUsers });

    [Fact]
    public async Task FailedRepeatJoinPreservesOriginalMembershipAndCapacity()
    {
        var (room, _) = Create();
        var registry = new Mock<IRoomRegistry>();
        registry.Setup(value => value.TryGetRoom(room.RoomId, out room)).Returns(true);
        var service = new RoomSessionService(registry.Object, Mock.Of<ILanguageValidator>(), Settings(1));
        await Assert.ThrowsAsync<IOException>(() => service.JoinAsync(room.RoomId, _connection, new("Alice"),
            () => Task.FromException(new IOException())));
        Assert.True(service.TryGetParticipant(room.RoomId, _connection, out _));
        await Assert.ThrowsAsync<AddRoomUserException>(() => service.JoinAsync(room.RoomId, new("second"), new("Bob"), () => Task.CompletedTask));
    }

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ConnectionId _connection = new("connection");
}
