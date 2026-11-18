using Abstractions;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using Models;

using Moq;

namespace Logic.Tests;

public sealed class RoomManagerTests
{
    [Fact(DisplayName = "CtorShouldThrowWhenRegistryIsNull")]
    [Trait("Category", "Unit")]
    public void CtorShouldThrowWhenRegistryIsNull()
    {
        var action = () => CreateManager(null!);

        action.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void PermissionDistinguishesMissingOwnedAndOtherRooms()
    {
        var room = CreateRoomState(RoomId.New(), "Room", "Owner");
        var registry = new Mock<IRoomRegistry>();
        registry.Setup(r => r.TryGetRoom(room.RoomId, out room)).Returns(true);
        var manager = CreateManager(registry.Object);
        Assert.True(manager.CanDelete(room.RoomId, new("Owner")));
        Assert.False(manager.CanDelete(room.RoomId, new("Other")));
        Assert.Null(manager.CanDelete(RoomId.New(), new("Owner")));
    }

    [Fact(DisplayName = "GetRoomsSnapshotShouldReturnOrderedViewsWithCanDelete")]
    [Trait("Category", "Unit")]
    public void GetRoomsSnapshotShouldReturnOrderedViewsWithCanDelete()
    {
        var registry = new Mock<IRoomRegistry>(MockBehavior.Strict);
        var adminRoom = CreateRoomState(RoomId.New(), "Zulu", "Admin");
        var otherRoom = CreateRoomState(RoomId.New(), "Alpha", "Root");
        registry.Setup(r => r.GetRoomsSnapshot())
            .Returns([adminRoom, otherRoom]);
        var manager = CreateManager(registry.Object);

        var views = manager.GetRoomsSnapshot(new AdminUser("Admin"));

        views.Should().HaveCount(2);
        views[0].Name.Value.Should().Be("Alpha");
        views[0].CanDelete.Should().BeFalse();
        views[1].Name.Value.Should().Be("Zulu");
        views[1].CanDelete.Should().BeTrue();
        registry.VerifyAll();
    }

    [Fact(DisplayName = "DeleteRoomAsyncShouldReturnNotFoundWhenMissing")]
    [Trait("Category", "Unit")]
    public async Task DeleteRoomAsyncShouldReturnNotFoundWhenMissing()
    {
        var registry = new Mock<IRoomRegistry>(MockBehavior.Strict);
        registry.Setup(r => r.TryGetRoom(It.IsAny<RoomId>(), out It.Ref<RoomState>.IsAny))
            .Returns(false);
        var manager = CreateManager(registry.Object);

        var result = await manager.DeleteRoomAsync(RoomId.New(), new AdminUser("Admin"), CancellationToken.None);

        result.Should().Be(RoomDeletionResult.NotFound);
        registry.VerifyAll();
    }

    [Fact(DisplayName = "DeleteRoomAsyncShouldReturnForbiddenWhenNotAllowed")]
    [Trait("Category", "Unit")]
    public async Task DeleteRoomAsyncShouldReturnForbiddenWhenNotAllowed()
    {
        var registry = new Mock<IRoomRegistry>(MockBehavior.Strict);
        var room = CreateRoomState(RoomId.New(), "Room", "Root");
        registry.Setup(r => r.TryGetRoom(room.RoomId, out room))
            .Returns(true);
        var manager = CreateManager(registry.Object);

        var result = await manager.DeleteRoomAsync(room.RoomId, new AdminUser("Admin"), CancellationToken.None);

        result.Should().Be(RoomDeletionResult.Forbidden);
        registry.VerifyAll();
        registry.Verify(r => r.DeleteRoomAsync(It.IsAny<RoomId>(), It.IsAny<RoomDeletionReason>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "DeleteRoomAsyncShouldReturnDeletedWhenSuccessful")]
    [Trait("Category", "Unit")]
    public async Task DeleteRoomAsyncShouldReturnDeletedWhenSuccessful()
    {
        var registry = new Mock<IRoomRegistry>(MockBehavior.Strict);
        var room = CreateRoomState(RoomId.New(), "Room", "Admin");
        registry.Setup(r => r.TryGetRoom(room.RoomId, out room))
            .Returns(true);
        registry.Setup(r => r.DeleteRoomAsync(
                room.RoomId,
                It.Is<RoomDeletionReason>(reason => reason.Value == "Room deleted by admin"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var manager = CreateManager(registry.Object);

        var result = await manager.DeleteRoomAsync(room.RoomId, new AdminUser("Admin"), CancellationToken.None);

        result.Should().Be(RoomDeletionResult.Deleted);
        registry.VerifyAll();
    }

    [Fact(DisplayName = "DeleteRoomAsyncShouldReturnNotFoundWhenDeleteFails")]
    [Trait("Category", "Unit")]
    public async Task DeleteRoomAsyncShouldReturnNotFoundWhenDeleteFails()
    {
        var registry = new Mock<IRoomRegistry>(MockBehavior.Strict);
        var room = CreateRoomState(RoomId.New(), "Room", "Admin");
        registry.Setup(r => r.TryGetRoom(room.RoomId, out room))
            .Returns(true);
        registry.Setup(r => r.DeleteRoomAsync(
                room.RoomId,
                It.IsAny<RoomDeletionReason>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var manager = CreateManager(registry.Object);

        var result = await manager.DeleteRoomAsync(room.RoomId, new AdminUser("Admin"), CancellationToken.None);

        result.Should().Be(RoomDeletionResult.NotFound);
        registry.VerifyAll();
    }

    private static RoomManager CreateManager(
        IRoomRegistry registry)
    {
        var notifier = new Mock<IRoomNotifier>();
        notifier.Setup(value => value.RoomKilledAsync(
                It.IsAny<RoomId>(),
                It.IsAny<RoomDeletionReason>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return new RoomManager(
            registry,
            notifier.Object,
            new Mock<ILogger<RoomManager>>().Object);
    }

    private static RoomState CreateRoomState(RoomId id, string name, string createdBy)
        => new(
            id,
            new RoomName(name),
            new RoomLanguage("csharp"),
            new RoomText(string.Empty),
            new RoomVersion(1),
            new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new AdminUser(createdBy));
}
