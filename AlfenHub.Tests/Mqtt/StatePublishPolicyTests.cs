using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class StatePublishPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Min = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(1);

    private static bool ShouldPublish(
        string json, string? lastJson, double? secondsSinceLast, bool sourceOnline = true)
        => StatePublishPolicy.ShouldPublish(
            sourceOnline,
            json,
            lastJson,
            secondsSinceLast is null ? null : T0,
            T0.AddSeconds(secondsSinceLast ?? 0),
            Min,
            Heartbeat);

    [Fact]
    public void Publishes_TheFirstTime()
    {
        Assert.True(ShouldPublish("{\"a\":1}", lastJson: null, secondsSinceLast: null));
    }

    [Fact]
    public void Publishes_WhenTheJsonDiffers_AndTheMinimumIntervalHasPassed()
    {
        Assert.True(ShouldPublish("{\"a\":2}", "{\"a\":1}", secondsSinceLast: 1));
        Assert.True(ShouldPublish("{\"a\":2}", "{\"a\":1}", secondsSinceLast: 5));
    }

    [Fact]
    public void DoesNotPublish_MoreOftenThanTheMinimumInterval()
    {
        Assert.False(ShouldPublish("{\"a\":2}", "{\"a\":1}", secondsSinceLast: 0));
        Assert.False(ShouldPublish("{\"a\":2}", "{\"a\":1}", secondsSinceLast: 0.999));
    }

    [Fact]
    public void DoesNotPublish_WhenNothingChanged_BeforeTheHeartbeat()
    {
        Assert.False(ShouldPublish("{\"a\":1}", "{\"a\":1}", secondsSinceLast: 1));
        Assert.False(ShouldPublish("{\"a\":1}", "{\"a\":1}", secondsSinceLast: 59.9));
    }

    [Fact]
    public void Publishes_AtLeastOncePerHeartbeat_AlsoWhenNothingChanged()
    {
        Assert.True(ShouldPublish("{\"a\":1}", "{\"a\":1}", secondsSinceLast: 60));
        Assert.True(ShouldPublish("{\"a\":1}", "{\"a\":1}", secondsSinceLast: 3600));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1d)]
    [InlineData(60d)]
    [InlineData(3600d)]
    public void NeverPublishes_WhileTheSourceIsOffline(double? secondsSinceLast)
    {
        Assert.False(ShouldPublish("{\"a\":2}", secondsSinceLast is null ? null : "{\"a\":1}", secondsSinceLast, sourceOnline: false));
    }

    [Fact]
    public void SourceAvailability_IsOfflineBeforeTheFirstSnapshot()
    {
        Assert.False(SourceAvailability.IsOnline(lastSnapshotAt: null, T0));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(10.001, false)]
    [InlineData(60, false)]
    public void SourceAvailability_GoesOfflineTenSecondsAfterTheLastSnapshot(double secondsAgo, bool expected)
    {
        Assert.Equal(expected, SourceAvailability.IsOnline(T0, T0.AddSeconds(secondsAgo)));
    }
}
