using AlfenHub.Application.Charging.Notifications;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AlfenHub.Tests.Application;

public class ChargerStateRefreshedNotificationHandlerTests
{
    private static ChargerStateRefreshedNotificationHandler CreateHandler(params FakeChargerOutput[] outputs)
        => new(outputs, NullLogger<ChargerStateRefreshedNotificationHandler>.Instance);

    [Fact]
    public async Task Handle_PublishesToEveryEnabledOutput()
    {
        var first = new FakeChargerOutput { Name = "First" };
        var second = new FakeChargerOutput { Name = "Second" };
        var charger = ChargerFactory.CreateSingleSocket();

        await CreateHandler(first, second).Handle(new ChargerStateRefreshedNotification(charger), CancellationToken.None);

        Assert.Same(charger, Assert.Single(first.Published));
        Assert.Same(charger, Assert.Single(second.Published));
    }

    [Fact]
    public async Task Handle_SkipsDisabledOutput()
    {
        var disabled = new FakeChargerOutput { IsEnabled = false };
        var enabled = new FakeChargerOutput();

        await CreateHandler(disabled, enabled).Handle(
            new ChargerStateRefreshedNotification(ChargerFactory.CreateSingleSocket()), CancellationToken.None);

        Assert.Empty(disabled.Published);
        Assert.Single(enabled.Published);
    }

    [Fact]
    public async Task Handle_WhenOneOutputThrows_StillPublishesToTheOthersAndDoesNotThrow()
    {
        var failing = new FakeChargerOutput { Failure = new InvalidOperationException("boom") };
        var healthy = new FakeChargerOutput();

        await CreateHandler(failing, healthy).Handle(
            new ChargerStateRefreshedNotification(ChargerFactory.CreateSingleSocket()), CancellationToken.None);

        Assert.Single(failing.Published);
        Assert.Single(healthy.Published);
    }

    [Fact]
    public async Task Handle_WithNoOutputs_DoesNothing()
    {
        await CreateHandler().Handle(
            new ChargerStateRefreshedNotification(ChargerFactory.CreateSingleSocket()), CancellationToken.None);
    }
}
