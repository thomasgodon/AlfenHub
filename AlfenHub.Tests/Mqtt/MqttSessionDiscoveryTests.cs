using System.Text.Json;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>When discovery is sent on a connection, and what follows it.</summary>
public class MqttSessionDiscoveryTests
{
    private const string DiscoveryTopic = "homeassistant/device/alfenhub_charger/config";
    private const string StatusTopic = "alfenhub/status";
    private const string AvailabilityTopic = "alfenhub/charger/availability";
    private const string StateTopic = "alfenhub/charger/state";
    private const string BirthTopic = "homeassistant/status";

    private static readonly CancellationToken None = CancellationToken.None;

    private static Task Birth(MqttSession session, string payload = "online")
        => session.HandleMessageAsync(new MqttInboundMessage(BirthTopic, payload, Retained: false), None);

    [Fact]
    public async Task Start_SubscribesToHomeAssistantsBirthMessage()
    {
        var harness = new MqttHarness();

        await harness.StartSessionAsync();

        Assert.Contains((BirthTopic, MqttQos.AtLeastOnce), harness.Connection.Subscriptions);
    }

    [Fact]
    public async Task Discovery_WaitsForTheFirstReading()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();

        // Connected, but the charger has not answered yet: serial and model are not known.
        await session.TickAsync(None);
        harness.Time.Advance(TimeSpan.FromSeconds(30));
        await session.TickAsync(None);
        Assert.Empty(harness.Connection.PublishedTo(DiscoveryTopic));

        await harness.PollAsync();
        await session.TickAsync(None);
        Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Fact]
    public async Task Discovery_IsSentWithQos1_NotRetained_AndCarriesTheChargersIdentity()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();

        await harness.PollAsync();
        await session.TickAsync(None);

        var discovery = Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
        Assert.Equal(MqttQos.AtLeastOnce, discovery.Qos);
        Assert.False(discovery.Retain); // retained discovery brings deleted entities back

        var root = JsonDocument.Parse(discovery.Payload).RootElement;
        Assert.Equal("00000R000", root.GetProperty("dev").GetProperty("sn").GetString());
        Assert.Equal("NG910", root.GetProperty("dev").GetProperty("mdl").GetString());
        Assert.Equal("6.1.0-4159", root.GetProperty("dev").GetProperty("sw").GetString());
        Assert.Equal("2.0.0", root.GetProperty("o").GetProperty("sw").GetString());
    }

    [Fact]
    public async Task AfterDiscovery_Republishes_Status_Availability_State_InThatOrder()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();
        harness.Connection.ClearPublished();

        await harness.PollAsync();
        await session.TickAsync(None);

        Assert.Equal(
            [DiscoveryTopic, StatusTopic, AvailabilityTopic, StateTopic],
            harness.Connection.PublishedTopics);
        Assert.Equal("online", harness.Connection.Published[1].Payload);
        Assert.Equal("online", harness.Connection.Published[2].Payload);
    }

    [Fact]
    public async Task Discovery_IsNotRepeatedOnLaterTicks()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();

        for (var second = 0; second < 120; second++)
        {
            await harness.PollAsync();
            await session.TickAsync(None);
            harness.Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Fact]
    public async Task AfterHomeAssistantsBirthMessage_SendsDiscoveryAgain_AfterTheDelay()
    {
        var harness = new MqttHarness { BirthDelay = TimeSpan.FromSeconds(3) };
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        await Birth(session);

        // Not at once, and not before the delay has passed.
        harness.Time.Advance(TimeSpan.FromSeconds(2.9));
        await session.TickAsync(None);
        Assert.Empty(harness.Connection.PublishedTo(DiscoveryTopic));

        harness.Time.Advance(TimeSpan.FromSeconds(0.1));
        await session.TickAsync(None);

        // Home Assistant restarted: the entities come back without restarting the hub, with their values.
        Assert.Equal(
            [DiscoveryTopic, StatusTopic, AvailabilityTopic, StateTopic],
            harness.Connection.PublishedTopics);

        // ... and only once.
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await harness.PollAsync();
        await session.TickAsync(None);
        Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Fact]
    public async Task ARepeatedBirthMessage_DoesNotPushTheDiscoveryFurtherAway()
    {
        var harness = new MqttHarness { BirthDelay = TimeSpan.FromSeconds(3) };
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        await Birth(session);
        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await Birth(session);
        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await session.TickAsync(None);

        Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("")]
    [InlineData("something")]
    public async Task OtherPayloadsOnTheBirthTopic_AreIgnored(string payload)
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        await Birth(session, payload);
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await session.TickAsync(None);

        Assert.Empty(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Fact]
    public async Task ABirthMessageBeforeTheFirstReading_IsAnsweredOnceTheReadingIsIn()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();

        await Birth(session);
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await session.TickAsync(None);
        Assert.Empty(harness.Connection.PublishedTo(DiscoveryTopic));

        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await session.TickAsync(None);

        Assert.Single(harness.Connection.PublishedTo(DiscoveryTopic));
    }

    [Fact]
    public async Task WhenTheDeviceInformationChanges_SendsDiscoveryAgain()
    {
        var harness = new MqttHarness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(WithFirmware("6.1.0-4159"));
        await session.TickAsync(None);

        // A firmware update: the charger reports a new version.
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        await harness.PollAsync(WithFirmware("6.2.0-4200"));
        await session.TickAsync(None);

        var discoveries = harness.Connection.PublishedTo(DiscoveryTopic);
        Assert.Equal(2, discoveries.Count);
        Assert.Contains("\"sw\":\"6.2.0-4200\"", discoveries[1].Payload);
    }

    [Fact]
    public async Task ASingleSocketStation_AnnouncesNoSocket2Entity_ATwoSocketStationDoes()
    {
        var single = new MqttHarness();
        var singleSession = await single.StartSessionAsync();
        await single.PollAsync(ChargerFactory.CreateSingleSocket());
        await singleSession.TickAsync(None);

        var dual = new MqttHarness();
        var dualSession = await dual.StartSessionAsync();
        await dual.PollAsync(ChargerFactory.CreateDualSocket());
        await dualSession.TickAsync(None);

        Assert.DoesNotContain("socket2_", single.Connection.PublishedTo(DiscoveryTopic).Single().Payload);
        Assert.Contains("\"socket2_real_power_sum\"", dual.Connection.PublishedTo(DiscoveryTopic).Single().Payload);
    }

    [Fact]
    public async Task ANewConnection_SendsDiscoveryAgain()
    {
        var harness = new MqttHarness();
        var first = await harness.StartSessionAsync();
        await harness.PollAsync();
        await first.TickAsync(None);

        harness.Connection.SimulateConnectionLoss();
        harness.Connection.ClearPublished();
        var second = await harness.StartSessionAsync();
        await second.TickAsync(None);

        // After a reconnect: status, discovery, (status,) availability, state.
        Assert.Equal(
            [StatusTopic, DiscoveryTopic, StatusTopic, AvailabilityTopic, StateTopic],
            harness.Connection.PublishedTopics);
    }

    [Fact]
    public async Task WithDiscoveryDisabled_NothingIsSentOrSubscribed()
    {
        var harness = new MqttHarness(options => options.DiscoveryEnabled = false);
        var session = await harness.StartSessionAsync();

        await harness.PollAsync();
        await session.TickAsync(None);
        await Birth(session);
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await session.TickAsync(None);

        Assert.DoesNotContain(harness.Connection.PublishedTopics, topic => topic.Contains("/config"));
        Assert.DoesNotContain(harness.Connection.Subscriptions, subscription => subscription.Filter == BirthTopic);
        // State and availability are still published.
        Assert.Single(harness.Connection.PublishedTo(StateTopic));
    }

    [Fact]
    public async Task TopicsFollowTheDiscoveryPrefixAndTheTopicPrefix()
    {
        var harness = new MqttHarness(options =>
        {
            options.TopicPrefix = "alfenhub2";
            options.DiscoveryPrefix = "ha";
        });
        var session = await harness.StartSessionAsync();

        await harness.PollAsync();
        await session.TickAsync(None);

        Assert.Contains(("ha/status", MqttQos.AtLeastOnce), harness.Connection.Subscriptions);
        Assert.Single(harness.Connection.PublishedTo("ha/device/alfenhub2_charger/config"));
    }

    [Fact]
    public async Task ThroughTheService_ABirthMessageFromTheBroker_LeadsToASecondDiscovery()
    {
        var harness = new MqttHarness();
        await harness.Service.StartAsync(None);
        await harness.PollAsync();
        await harness.RunUntilAsync(
            () => harness.Connection.PublishedTo(DiscoveryTopic).Count == 1, "the first discovery");

        // Keep the charger "online" while the fake clock moves.
        await harness.Connection.DeliverAsync(BirthTopic, "online");
        await harness.RunUntilAsync(
            () => harness.Connection.PublishedTo(DiscoveryTopic).Count == 2, "discovery again after the birth message");

        await harness.Service.StopAsync(None);
    }

    private static Charger WithFirmware(string firmwareVersion)
    {
        var socket = ChargerFactory.CreateSingleSocket().Sockets.Single();
        return Charger.FromSnapshot(
            new ElectricCurrent(32f), new Temperature(21.5f), ocppState: 2, totalSockets: 1, [socket],
            name: "ALF_1000", manufacturer: "Alfen NV", firmwareVersion: firmwareVersion,
            platformType: "NG910", serialNumber: "00000R000");
    }
}
