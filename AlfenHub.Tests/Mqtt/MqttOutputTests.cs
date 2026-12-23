using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class MqttOutputTests
{
    [Fact]
    public void PublishAsync_CompletesSynchronously_EvenWithoutAConnection()
    {
        var harness = new MqttHarness();

        var task = harness.Output.PublishAsync(ChargerFactory.CreateSingleSocket(), CancellationToken.None);

        // The polling loop is never held up: nothing is sent from here.
        Assert.True(task.IsCompletedSuccessfully);
        Assert.Empty(harness.Connection.Published);
        Assert.Empty(harness.Connection.Connects);
    }

    [Fact]
    public async Task PublishAsync_KeepsOnlyTheNewestSnapshot()
    {
        var harness = new MqttHarness();
        var first = ChargerFactory.CreateSingleSocket(realPower: 1000f);
        var second = ChargerFactory.CreateSingleSocket(realPower: 2000f);

        await harness.Output.PublishAsync(first, CancellationToken.None);
        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.Output.PublishAsync(second, CancellationToken.None);

        var latest = harness.Output.Latest;
        Assert.NotNull(latest);
        Assert.Same(second, latest.Charger);
        Assert.Equal(MqttHarness.Start.AddSeconds(1), latest.ReceivedAt);
    }

    [Fact]
    public void Latest_IsNullBeforeTheFirstSnapshot()
    {
        Assert.Null(new MqttHarness().Output.Latest);
    }

    [Fact]
    public void Describes_ItselfForTheDashboard()
    {
        var disabled = new MqttHarness(options => options.Enabled = false);
        var withoutHost = new MqttHarness(options => options.Host = "");
        var enabled = new MqttHarness();

        Assert.Equal("MQTT", enabled.Output.Name);
        Assert.True(enabled.Output.IsSwitchedOn);
        Assert.True(enabled.Output.IsEnabled);
        Assert.False(enabled.Output.IsConnected);

        // Switched off: not on the dashboard at all.
        Assert.False(disabled.Output.IsSwitchedOn);
        Assert.False(disabled.Output.IsEnabled);

        // On by default, but with nothing to connect to: it does not run, and the dashboard shows
        // it as "not configured" rather than "connecting…".
        Assert.True(withoutHost.Output.IsSwitchedOn);
        Assert.False(withoutHost.Output.IsEnabled);
    }
}
