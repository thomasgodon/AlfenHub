using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class MqttOptionsTests
{
    [Fact]
    public void Defaults_MatchTheSharedContract_ExceptThatMqttIsOn()
    {
        var options = new MqttOptions();

        // MQTT is the hub's default output: on, and waiting for a host.
        Assert.True(options.Enabled);
        Assert.Null(options.Host);
        Assert.False(options.IsActive);
        Assert.False(options.UseTls);
        Assert.False(options.AllowUntrustedCertificates);
        Assert.Equal("alfenhub", options.TopicPrefix);
        Assert.True(options.DiscoveryEnabled);
        Assert.Equal("homeassistant", options.DiscoveryPrefix);
        Assert.Equal(TimeSpan.FromSeconds(1), options.MinPublishInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), options.HeartbeatInterval);
    }

    [Theory]
    [InlineData(true, "mqtt.example.com", true)]
    [InlineData(true, null, false)]
    [InlineData(true, "", false)]
    [InlineData(true, "  ", false)]
    [InlineData(false, "mqtt.example.com", false)]
    [InlineData(false, null, false)]
    public void IsActive_NeedsTheSwitchAndAHost(bool enabled, string? host, bool expected)
    {
        Assert.Equal(expected, new MqttOptions { Enabled = enabled, Host = host }.IsActive);
    }

    [Fact]
    public void EffectivePort_Is1883WithoutTls()
    {
        Assert.Equal(1883, new MqttOptions().EffectivePort);
    }

    [Fact]
    public void EffectivePort_Is8883WithTls()
    {
        Assert.Equal(8883, new MqttOptions { UseTls = true }.EffectivePort);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EffectivePort_AnExplicitPortAlwaysWins(bool useTls)
    {
        Assert.Equal(1884, new MqttOptions { UseTls = useTls, Port = 1884 }.EffectivePort);
    }

    [Fact]
    public void EffectiveClientId_DefaultsToTheTopicPrefix()
    {
        Assert.Equal("alfenhub", new MqttOptions().EffectiveClientId);
        Assert.Equal("alfenhub2", new MqttOptions { TopicPrefix = "alfenhub2" }.EffectiveClientId);
        Assert.Equal("garage", new MqttOptions { TopicPrefix = "alfenhub2", ClientId = "garage" }.EffectiveClientId);
    }

    [Fact]
    public void Topics_WithTheDefaultPrefix()
    {
        var topics = new MqttTopics(new MqttOptions());

        Assert.Equal("alfenhub_charger", topics.DeviceId);
        Assert.Equal("alfenhub/status", topics.Status);
        Assert.Equal("alfenhub/charger/availability", topics.Availability);
        Assert.Equal("alfenhub/charger/state", topics.State);
        Assert.Equal("alfenhub/charger/set/+", topics.CommandFilter);
        Assert.Equal("alfenhub/charger/set/socket1_slave_max_current", topics.Command("socket1_slave_max_current"));
        Assert.Equal("homeassistant/device/alfenhub_charger/config", topics.Discovery);
        Assert.Equal("homeassistant/status", topics.HomeAssistantStatus);
    }

    [Fact]
    public void Topics_FollowThePrefixes()
    {
        var topics = new MqttTopics(new MqttOptions { TopicPrefix = "/alfenhub2/", DiscoveryPrefix = "ha" });

        Assert.Equal("alfenhub2_charger", topics.DeviceId);
        Assert.Equal("alfenhub2/status", topics.Status);
        Assert.Equal("alfenhub2/charger/state", topics.State);
        Assert.Equal("ha/device/alfenhub2_charger/config", topics.Discovery);
        Assert.Equal("ha/status", topics.HomeAssistantStatus);
    }

    [Fact]
    public void Topics_DeviceIdHoldsOnlyCharactersHomeAssistantAllows()
    {
        var topics = new MqttTopics(new MqttOptions { TopicPrefix = "home/alfen hub" });

        Assert.Equal("home_alfen_hub_charger", topics.DeviceId);
        Assert.Equal("home/alfen hub/status", topics.Status);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(7, 30)]
    [InlineData(1000, 30)]
    public void Backoff_GrowsFromOneToThirtySeconds(int failedAttempts, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), MqttBackoff.Delay(failedAttempts));
    }
}
