using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>
/// <c>P/charger/state</c> and <c>P/charger/availability</c> on one connection. The test drives the
/// session and the clock itself, so nothing here waits or sleeps.
/// </summary>
public class MqttSessionStateTests
{
    private const string StateTopic = "alfenhub/charger/state";
    private const string AvailabilityTopic = "alfenhub/charger/availability";

    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Discovery has its own tests; here it would only add noise.</summary>
    private static MqttHarness Harness() => new(options => options.DiscoveryEnabled = false);

    [Fact]
    public async Task BeforeTheFirstSuccessfulPoll_AvailabilityIsOffline_AndNoStateIsPublished()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        await session.TickAsync(None);
        await session.TickAsync(None);

        // Published once, retained with QoS 1: it replaces a stale retained "online" from the previous run.
        var availability = Assert.Single(harness.Connection.PublishedTo(AvailabilityTopic));
        Assert.Equal(new PublishedMessage(AvailabilityTopic, "offline", MqttQos.AtLeastOnce, Retain: true), availability);
        Assert.Empty(harness.Connection.PublishedTo(StateTopic));
    }

    [Fact]
    public async Task AfterAPoll_PublishesOnline_ThenTheState()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        await harness.PollAsync();
        await session.TickAsync(None);

        var published = harness.Connection.Published;
        Assert.Equal(2, published.Count);
        Assert.Equal(new PublishedMessage(AvailabilityTopic, "online", MqttQos.AtLeastOnce, Retain: true), published[0]);
        Assert.Equal(StateTopic, published[1].Topic);
        Assert.Equal(MqttQos.AtMostOnce, published[1].Qos);
        Assert.True(published[1].Retain);
        Assert.Equal(ChargerStateJson.Build(ChargerFactory.CreateSingleSocket()), published[1].Payload);
    }

    [Fact]
    public async Task AnIdleCharger_ProducesOneStateMessagePerMinute()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        // Five minutes of polls, one a second, always the same readings.
        for (var second = 0; second < 300; second++)
        {
            await harness.PollAsync(ChargerFactory.CreateSingleSocket());
            await session.TickAsync(None);
            harness.Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(5, harness.Connection.PublishedTo(StateTopic).Count);
        Assert.Single(harness.Connection.PublishedTo(AvailabilityTopic));
    }

    [Fact]
    public async Task ValuesThatTickEverySecond_DoNotCauseAMessage_ButGoOutWithTheHeartbeat()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        // Five minutes of polls, one a second: nothing changes but the countdown of the setpoint.
        for (var second = 0; second < 300; second++)
        {
            // ... and the station's uptime and clock, and the age of the meter's last value.
            await harness.PollAsync(ChargerFactory.CreateSingleSocket(
                setpointValidForSeconds: 300 - second,
                uptimeSeconds: 1000 + second,
                stationTimeOffsetSeconds: second,
                meterValueAgeSeconds: second % 3));
            await session.TickAsync(None);
            harness.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var state = harness.Connection.PublishedTo(StateTopic);
        Assert.Equal(5, state.Count);

        // Each heartbeat carries the value of that moment, not the one first published.
        Assert.Contains("\"socket1_slave_max_current_valid_time\":300,", state[0].Payload);
        Assert.Contains("\"socket1_slave_max_current_valid_time\":240,", state[1].Payload);
        Assert.Contains("\"socket1_slave_max_current_valid_time\":60,", state[4].Payload);
        Assert.Contains("\"station_uptime\":1000,", state[0].Payload);
        Assert.Contains("\"station_uptime\":1240,", state[4].Payload);
    }

    [Fact]
    public async Task ATickingValue_GoesOutWithTheNextRealChange()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 1000f, setpointValidForSeconds: 60));
        await session.TickAsync(None);

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 1000f, setpointValidForSeconds: 58));
        await session.TickAsync(None);
        Assert.Single(harness.Connection.PublishedTo(StateTopic));

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 2000f, setpointValidForSeconds: 56));
        await session.TickAsync(None);

        var state = harness.Connection.PublishedTo(StateTopic);
        Assert.Equal(2, state.Count);
        Assert.Contains("\"socket1_slave_max_current_valid_time\":56,", state[1].Payload);
    }

    [Fact]
    public async Task WhenTheSetpointExpires_TheStateIsPublishedAtOnce()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 1));
        await session.TickAsync(None);

        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 0));
        await session.TickAsync(None);

        var state = harness.Connection.PublishedTo(StateTopic);
        Assert.Equal(2, state.Count);
        Assert.Contains("\"socket1_slave_max_current_valid\":false,", state[1].Payload);
        Assert.Contains("\"socket1_slave_max_current_valid_time\":0,", state[1].Payload);
    }

    [Fact]
    public async Task AChargingCharger_ProducesAtMostOneStateMessagePerSecond()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        // Ten seconds, a new reading every 250 ms.
        for (var step = 0; step < 40; step++)
        {
            await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 3000f + (step * 10f)));
            await session.TickAsync(None);
            harness.Time.Advance(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(10, harness.Connection.PublishedTo(StateTopic).Count);
    }

    [Fact]
    public async Task AChangedReading_IsPublishedOnALaterTick_OnceTheMinimumIntervalHasPassed()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 1000f));
        await session.TickAsync(None);

        // A new reading 400 ms later: too soon.
        harness.Time.Advance(TimeSpan.FromMilliseconds(400));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 2000f));
        await session.TickAsync(None);
        Assert.Single(harness.Connection.PublishedTo(StateTopic));

        // No new poll, but the loop ticks again after the interval: the newest reading goes out.
        harness.Time.Advance(TimeSpan.FromMilliseconds(600));
        await session.TickAsync(None);

        var state = harness.Connection.PublishedTo(StateTopic);
        Assert.Equal(2, state.Count);
        Assert.Contains("\"socket1_real_power_sum\":2000,", state[1].Payload);
    }

    [Fact]
    public async Task ReadingsThatDifferOnlyInNoise_AreTheSameState()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 3680.2f));
        await session.TickAsync(None);
        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await harness.PollAsync(ChargerFactory.CreateSingleSocket(realPower: 3680.4f));
        await session.TickAsync(None);

        // Whole watts: nothing changed, so nothing is sent.
        Assert.Single(harness.Connection.PublishedTo(StateTopic));
    }

    [Fact]
    public async Task WhenTheChargerStopsAnswering_AvailabilityGoesOfflineAfterTenSeconds_AndNoStateIsPublished()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        // Polls fail from here on: nothing is handed over. The loop keeps ticking.
        for (var second = 1; second <= 10; second++)
        {
            harness.Time.Advance(TimeSpan.FromSeconds(1));
            await session.TickAsync(None);
        }

        Assert.Empty(harness.Connection.Published); // still within the 10 s

        // ... for two more minutes: past the heartbeat as well.
        for (var second = 0; second < 120; second++)
        {
            harness.Time.Advance(TimeSpan.FromSeconds(1));
            await session.TickAsync(None);
        }

        var offline = Assert.Single(harness.Connection.Published);
        Assert.Equal(new PublishedMessage(AvailabilityTopic, "offline", MqttQos.AtLeastOnce, Retain: true), offline);
    }

    [Fact]
    public async Task WhenTheChargerAnswersAgain_PublishesOnlineAndAStateMessage()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();
        await harness.PollAsync();
        await session.TickAsync(None);
        harness.Time.Advance(TimeSpan.FromSeconds(30));
        await session.TickAsync(None);
        harness.Connection.ClearPublished();

        // The same readings as before the outage: the state is still sent, the heartbeat is long due.
        harness.Time.Advance(TimeSpan.FromSeconds(45));
        await harness.PollAsync();
        await session.TickAsync(None);

        var published = harness.Connection.Published;
        Assert.Equal(2, published.Count);
        Assert.Equal((AvailabilityTopic, "online"), (published[0].Topic, published[0].Payload));
        Assert.Equal(StateTopic, published[1].Topic);
    }

    [Fact]
    public async Task ANewConnection_StartsFromScratch()
    {
        var harness = Harness();
        var first = await harness.StartSessionAsync();
        await harness.PollAsync();
        await first.TickAsync(None);

        // The broker connection is lost and re-established within a second: a new session.
        harness.Connection.SimulateConnectionLoss();
        harness.Time.Advance(TimeSpan.FromMilliseconds(500));
        harness.Connection.ClearPublished();
        var second = await harness.StartSessionAsync();
        await second.TickAsync(None);

        // Status, availability, state - although nothing changed and the minimum interval has not passed.
        Assert.Equal(
            ["alfenhub/status", AvailabilityTopic, StateTopic],
            harness.Connection.PublishedTopics);
        Assert.Equal("online", harness.Connection.Published[0].Payload);
        Assert.Equal("online", harness.Connection.Published[1].Payload);
    }

    [Fact]
    public async Task ATwoSocketStation_PublishesTheSocket2Keys()
    {
        var harness = Harness();
        var session = await harness.StartSessionAsync();

        await harness.PollAsync(ChargerFactory.CreateDualSocket());
        await session.TickAsync(None);

        var state = Assert.Single(harness.Connection.PublishedTo(StateTopic));
        Assert.Contains("\"socket2_real_power_sum\":1840,", state.Payload);
    }

    [Fact]
    public async Task TopicsFollowTheTopicPrefix()
    {
        var harness = new MqttHarness(options =>
        {
            options.DiscoveryEnabled = false;
            options.TopicPrefix = "alfenhub2";
        });
        var session = await harness.StartSessionAsync();

        await harness.PollAsync();
        await session.TickAsync(None);

        Assert.Equal(
            ["alfenhub2/status", "alfenhub2/charger/availability", "alfenhub2/charger/state"],
            harness.Connection.PublishedTopics);
    }
}
