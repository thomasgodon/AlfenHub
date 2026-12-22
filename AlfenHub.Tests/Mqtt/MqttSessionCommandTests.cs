using System.Text.Json;
using AlfenHub.Application.Charging.Commands;
using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>The max-current command: <c>P/charger/set/socket&lt;n&gt;_slave_max_current</c>.</summary>
public class MqttSessionCommandTests
{
    private const string Socket1Topic = "alfenhub/charger/set/socket1_slave_max_current";
    private const string Socket2Topic = "alfenhub/charger/set/socket2_slave_max_current";
    private const string DiscoveryTopic = "homeassistant/device/alfenhub_charger/config";

    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A session with a reachable charger (station maximum 32 A, as the factory builds it).</summary>
    private static async Task<(MqttHarness Harness, MqttSession Session)> OnlineAsync(
        double? maxCurrent = null, bool dualSocket = false)
    {
        var harness = new MqttHarness(maxCurrent: maxCurrent);
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(dualSocket ? ChargerFactory.CreateDualSocket() : ChargerFactory.CreateSingleSocket());
        await session.TickAsync(None);
        return (harness, session);
    }

    private static SetSocketMaxCurrentCommand SingleCommand(MqttHarness harness)
        => Assert.IsType<SetSocketMaxCurrentCommand>(Assert.Single(harness.Sender.Sent));

    [Fact]
    public async Task Start_SubscribesToTheCommandTopics_WithQos1()
    {
        var harness = new MqttHarness();

        await harness.StartSessionAsync();

        Assert.Contains(("alfenhub/charger/set/+", MqttQos.AtLeastOnce), harness.Connection.Subscriptions);
    }

    [Fact]
    public async Task Start_SubscribesToTheCommandTopics_AlsoWithDiscoveryDisabled()
    {
        var harness = new MqttHarness(options => options.DiscoveryEnabled = false);

        await harness.StartSessionAsync();

        Assert.Equal([("alfenhub/charger/set/+", MqttQos.AtLeastOnce)], harness.Connection.Subscriptions);
    }

    [Fact]
    public async Task AValidCommand_SendsOneCommandForSocket1()
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, "16.5");

        var command = SingleCommand(harness);
        Assert.Equal(1, command.SocketId.Value);
        Assert.Equal(16.5f, command.MaxCurrent.Amperes);
        Assert.Empty(harness.Log.At(LogLevel.Warning));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("32")]
    public async Task ValuesFromZeroUpToTheStationsMaximum_AreAccepted(string payload)
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, payload);

        Assert.Equal(float.Parse(payload), SingleCommand(harness).MaxCurrent.Amperes);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("32.1")]
    [InlineData("NaN")]
    [InlineData("")]
    [InlineData("16,5")]
    public async Task AnInvalidPayload_IsAWarning_AndChangesNothing(string payload)
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, payload);

        Assert.Empty(harness.Sender.Sent);
        var warning = Assert.Single(harness.Log.At(LogLevel.Warning));
        Assert.Contains(Socket1Topic, warning.Message);
    }

    [Fact]
    public async Task TheOptionIsTheLimit_WhenItIsSet()
    {
        var (harness, session) = await OnlineAsync(maxCurrent: 16);

        await MqttHarness.DeliverAsync(session, Socket1Topic, "16.1");
        Assert.Empty(harness.Sender.Sent);

        await MqttHarness.DeliverAsync(session, Socket1Topic, "16");
        Assert.Equal(16f, SingleCommand(harness).MaxCurrent.Amperes);
    }

    [Fact]
    public async Task ARetainedMessage_IsIgnored()
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, "16", retained: true);

        Assert.Empty(harness.Sender.Sent);
        Assert.Contains(harness.Log.At(LogLevel.Warning), entry => entry.Message.Contains("retained"));
    }

    [Theory]
    [InlineData("alfenhub/charger/set/socket1_real_power_sum")]
    [InlineData("alfenhub/charger/set/slave_max_current")]
    [InlineData("alfenhub/charger/set/socket3_slave_max_current")]
    [InlineData("alfenhub/charger/set/")]
    public async Task AnUnknownKey_IsAWarning_AndChangesNothing(string topic)
    {
        var (harness, session) = await OnlineAsync(dualSocket: true);

        await MqttHarness.DeliverAsync(session, topic, "16");

        Assert.Empty(harness.Sender.Sent);
        Assert.Single(harness.Log.At(LogLevel.Warning));
    }

    [Fact]
    public async Task BeforeTheFirstSuccessfulPoll_ACommandIsRejected()
    {
        var harness = new MqttHarness(maxCurrent: 16);
        var session = await harness.StartSessionAsync();
        await session.TickAsync(None);

        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");

        Assert.Empty(harness.Sender.Sent);
        Assert.Contains(harness.Log.At(LogLevel.Warning), entry => entry.Message.Contains("not reachable"));
    }

    [Fact]
    public async Task WhileTheChargerIsUnreachable_ACommandIsRejected_AndNothingIsAppliedLater()
    {
        var (harness, session) = await OnlineAsync();

        // No successful poll for more than 10 s.
        harness.Time.Advance(TimeSpan.FromSeconds(11));
        await session.TickAsync(None);
        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");

        Assert.Empty(harness.Sender.Sent);
        Assert.Contains(harness.Log.At(LogLevel.Warning), entry => entry.Message.Contains("not reachable"));

        // The charger answers again: the rejected command was not queued.
        await harness.PollAsync();
        await session.TickAsync(None);
        Assert.Empty(harness.Sender.Sent);

        // A new command works.
        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");
        Assert.Equal(10f, SingleCommand(harness).MaxCurrent.Amperes);
    }

    [Fact]
    public async Task ARepeatedIdenticalCommand_IsForwardedEveryTime()
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");
        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");

        Assert.Equal(2, harness.Sender.Sent.Count);
    }

    [Fact]
    public async Task ATwoSocketStation_TakesACommandForSocket2()
    {
        var (harness, session) = await OnlineAsync(dualSocket: true);

        await MqttHarness.DeliverAsync(session, Socket2Topic, "8");

        var command = SingleCommand(harness);
        Assert.Equal(2, command.SocketId.Value);
        Assert.Equal(8f, command.MaxCurrent.Amperes);
    }

    [Fact]
    public async Task ASingleSocketStation_RejectsACommandForSocket2()
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket2Topic, "8");

        Assert.Empty(harness.Sender.Sent);
        Assert.Single(harness.Log.At(LogLevel.Warning));
    }

    [Fact]
    public async Task WithoutAUsableLimit_ACommandIsRejected_AndTheNumberIsNotAnnounced()
    {
        // The station does not report its maximum current and the option is not set.
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(ChargerFactory.CreateSingleSocketWithUnknownReadings());
        await session.TickAsync(None);

        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");

        Assert.Empty(harness.Sender.Sent);
        var discovery = Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
        Assert.DoesNotContain("\"socket1_slave_max_current\":{", discovery.Payload);
        Assert.Contains("\"socket1_slave_max_current_valid\":{", discovery.Payload);
        Assert.Contains(
            harness.Log.At(LogLevel.Warning),
            entry => entry.Message.Contains("AlfenModbusOptions__MaxCurrent"));
    }

    [Theory]
    [InlineData(null, 32d)] // the station's maximum
    [InlineData(16d, 16d)]  // the option
    public async Task TheNumbersMaxInDiscovery_IsTheLimitTheHubEnforces(double? option, double expectedMax)
    {
        var (harness, session) = await OnlineAsync(maxCurrent: option);

        var discovery = Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
        var number = JsonDocument.Parse(discovery.Payload).RootElement
            .GetProperty("cmps").GetProperty("socket1_slave_max_current");
        Assert.Equal(expectedMax, number.GetProperty("max").GetDouble());
        Assert.Equal(Socket1Topic, number.GetProperty("command_topic").GetString());

        // One above is rejected, the maximum itself accepted.
        await MqttHarness.DeliverAsync(session, Socket1Topic, (expectedMax + 0.1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(harness.Sender.Sent);
        await MqttHarness.DeliverAsync(session, Socket1Topic, expectedMax.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Single(harness.Sender.Sent);
    }

    [Fact]
    public async Task WhenTheLimitBecomesKnownLater_DiscoveryIsSentAgain_WithTheNumber()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(ChargerFactory.CreateSingleSocketWithUnknownReadings());
        await session.TickAsync(None);

        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket());
        await session.TickAsync(None);

        var discoveries = harness.Connection.PublishedTo(DiscoveryTopic);
        Assert.Equal(2, discoveries.Count);
        Assert.Contains("\"socket1_slave_max_current\":{", discoveries[1].Payload);
    }

    [Fact]
    public async Task ACommandThatFailsToApply_DoesNotThrow()
    {
        var (harness, session) = await OnlineAsync();
        harness.Sender.Failure = new InvalidOperationException("The handler failed.");

        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");

        Assert.Contains(harness.Log.At(LogLevel.Error), entry => entry.Message.Contains(Socket1Topic));
    }

    [Fact]
    public async Task ALongOrOddPayload_IsCutBeforeItIsLogged()
    {
        var (harness, session) = await OnlineAsync();

        await MqttHarness.DeliverAsync(session, Socket1Topic, new string('9', 5000) + "\r\nFAKE LOG LINE");

        var warning = Assert.Single(harness.Log.At(LogLevel.Warning));
        Assert.True(warning.Message.Length < 400);
        Assert.DoesNotContain("\n", warning.Message);
        Assert.DoesNotContain("FAKE LOG LINE", warning.Message);
    }

    [Fact]
    public async Task TopicsFollowTheTopicPrefix()
    {
        var harness = new MqttHarness(options => options.TopicPrefix = "alfenhub2");
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);

        // The default prefix is somebody else's hub.
        await MqttHarness.DeliverAsync(session, Socket1Topic, "10");
        Assert.Empty(harness.Sender.Sent);

        await MqttHarness.DeliverAsync(session, "alfenhub2/charger/set/socket1_slave_max_current", "10");
        Assert.Single(harness.Sender.Sent);
    }

    [Fact]
    public async Task ThroughTheService_ACommandFromTheBroker_IsApplied()
    {
        var harness = new MqttHarness();
        await harness.Service.StartAsync(None);
        await harness.PollAsync();
        await harness.RunUntilAsync(
            () => harness.Connection.PublishedTo("alfenhub/charger/state").Count > 0, "the first state message");

        await harness.Connection.DeliverAsync(Socket1Topic, "12.5");
        await harness.RunUntilAsync(() => harness.Sender.Sent.Count == 1, "the command is forwarded");

        Assert.Equal(12.5f, Assert.IsType<SetSocketMaxCurrentCommand>(harness.Sender.Sent[0]).MaxCurrent.Amperes);
        await harness.Service.StopAsync(None);
    }
}
