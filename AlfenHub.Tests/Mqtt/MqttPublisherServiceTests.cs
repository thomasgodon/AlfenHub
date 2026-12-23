using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>The background service against a fake connection: no broker, no network.</summary>
public class MqttPublisherServiceTests
{
    private const string StatusTopic = "alfenhub/status";

    private static bool IsOnline(MqttHarness harness)
        => harness.Connection.PublishedTo(StatusTopic).Any(message => message.Payload == "online");

    [Fact]
    public async Task Disabled_DoesNothingAndLogsNothing()
    {
        var harness = new MqttHarness(options => options.Enabled = false);

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.Service.ExecuteTask!;

        Assert.Empty(harness.Connection.Connects);
        Assert.Empty(harness.Connection.Published);
        Assert.Empty(harness.Log.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task EnabledWithoutHost_LogsExactlyOneWarningAndNeverConnects(string? host)
    {
        var harness = new MqttHarness(options => options.Host = host);

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.Service.ExecuteTask!;

        // MQTT is on by default, so this is a hub without MQTT settings: a hint, not an error.
        Assert.Empty(harness.Connection.Connects);
        var entry = Assert.Single(harness.Log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("MqttOptions__Host", entry.Message);
        Assert.Contains("MqttOptions__Enabled=false", entry.Message);
        Assert.False(harness.Output.IsEnabled);
    }

    [Fact]
    public async Task WithTheDefaultOptions_AndOnlyAHost_Connects()
    {
        var harness = new MqttHarness();
        var defaults = new MqttOptions { Host = harness.Options.Host };

        // The harness sets nothing but what a user must set: the switch is on by default.
        Assert.Equal(defaults.Enabled, harness.Options.Enabled);
        Assert.True(defaults.IsActive);

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "the hub says online");
        await harness.Service.StopAsync(CancellationToken.None);

        Assert.Single(harness.Connection.Connects);
    }

    [Fact]
    public async Task UnreadableCaCertificate_LogsExactlyOneErrorAndNeverConnects()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"alfenhub-test-{Guid.NewGuid():N}.crt");
        var harness = new MqttHarness(options =>
        {
            options.UseTls = true;
            options.CaCertificatePath = missing;
        });

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.Service.ExecuteTask!;

        Assert.Empty(harness.Connection.Connects);
        var entry = Assert.Single(harness.Log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("CaCertificatePath", entry.Message);
    }

    [Fact]
    public async Task Connect_SetsTheLastWill_RequestsACleanSession_AndSaysOnline()
    {
        var harness = new MqttHarness();

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published");

        var settings = Assert.Single(harness.Connection.Connects);
        Assert.Equal("broker.example.lan", settings.Host);
        Assert.Equal(1883, settings.Port);
        Assert.Equal("alfenhub", settings.ClientId);
        Assert.True(settings.CleanSession);
        Assert.False(settings.UseTls);
        Assert.Equal(StatusTopic, settings.WillTopic);
        Assert.Equal("offline", settings.WillPayload);
        Assert.Equal(MqttQos.AtLeastOnce, settings.WillQos);
        Assert.True(settings.WillRetain);

        var online = harness.Connection.PublishedTo(StatusTopic)[0];
        Assert.Equal(new PublishedMessage(StatusTopic, "online", MqttQos.AtLeastOnce, Retain: true), online);

        await harness.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Connect_PassesTheTlsSettingsOn()
    {
        using var ca = MqttCertificatesTests.CreateCa("CN=Test CA");
        var caPath = Path.Combine(Path.GetTempPath(), $"alfenhub-test-{Guid.NewGuid():N}.crt");
        await File.WriteAllTextAsync(caPath, ca.ExportCertificatePem());
        try
        {
            var harness = new MqttHarness(options =>
            {
                options.UseTls = true;
                options.CaCertificatePath = caPath;
                options.Username = "alfenhub";
                options.Password = "secret";
                options.ClientId = "garage";
            });

            await harness.Service.StartAsync(CancellationToken.None);
            await harness.RunUntilAsync(() => IsOnline(harness), "status online published");

            var settings = Assert.Single(harness.Connection.Connects);
            Assert.True(settings.UseTls);
            Assert.Equal(8883, settings.Port);
            Assert.Equal(caPath, settings.CaCertificatePath);
            Assert.False(settings.AllowUntrustedCertificates);
            Assert.Equal("alfenhub", settings.Username);
            Assert.Equal("secret", settings.Password);
            Assert.Equal("garage", settings.ClientId);

            // TLS with a checked certificate: nothing to warn about.
            Assert.Empty(harness.Log.At(LogLevel.Warning));

            await harness.Service.StopAsync(CancellationToken.None);
        }
        finally
        {
            File.Delete(caPath);
        }
    }

    [Fact]
    public async Task AllowUntrustedCertificates_IsPassedOn_WithOneWarning()
    {
        var harness = new MqttHarness(options =>
        {
            options.UseTls = true;
            options.AllowUntrustedCertificates = true;
        });

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published");

        Assert.True(Assert.Single(harness.Connection.Connects).AllowUntrustedCertificates);
        var warning = Assert.Single(harness.Log.At(LogLevel.Warning));
        Assert.Contains("AllowUntrustedCertificates", warning.Message);

        await harness.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PasswordWithoutTlsToAnotherMachine_WarnsExactlyOnce_AndStillConnects()
    {
        var harness = new MqttHarness(options =>
        {
            options.Username = "alfenhub";
            options.Password = "s3cret-pass";
        });
        harness.Connection.ConnectFailures = 2;

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published after two failed connects");
        await harness.Service.StopAsync(CancellationToken.None);

        Assert.Single(harness.Log.Entries, entry => entry.Message.Contains("sent unencrypted"));
        // The password appears in no log line - not in the warning, not in a connect or retry line.
        Assert.DoesNotContain(harness.Log.Entries, entry => entry.Message.Contains("s3cret-pass"));
    }

    [Fact]
    public async Task PasswordToLocalhost_DoesNotWarn()
    {
        var harness = new MqttHarness(options =>
        {
            options.Host = "localhost";
            options.Password = "s3cret-pass";
        });

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published");
        await harness.Service.StopAsync(CancellationToken.None);

        Assert.Empty(harness.Log.At(LogLevel.Warning));
    }

    [Fact]
    public async Task UnreachableBroker_RetriesWithGrowingDelays()
    {
        var harness = new MqttHarness();
        harness.Connection.ConnectFailures = 3;

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published after three failed connects");
        await harness.Service.StopAsync(CancellationToken.None);

        Assert.Equal(4, harness.Connection.Connects.Count);
        var retries = harness.Log.Entries
            .Where(entry => entry.Message.StartsWith("Reconnecting"))
            .Select(entry => entry.Message)
            .ToList();
        Assert.Equal(
            [
                "Reconnecting to the MQTT broker in 1 s",
                "Reconnecting to the MQTT broker in 2 s",
                "Reconnecting to the MQTT broker in 4 s"
            ],
            retries);
    }

    [Fact]
    public async Task LostConnection_ReconnectsAndSaysOnlineAgain()
    {
        var harness = new MqttHarness();

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published");

        harness.Connection.ClearPublished();
        harness.Connection.SimulateConnectionLoss();
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published again after the reconnect");

        Assert.Equal(2, harness.Connection.Connects.Count);
        Assert.True(harness.Output.IsConnected);

        await harness.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stop_SaysOfflineAndDisconnects()
    {
        var harness = new MqttHarness();
        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => IsOnline(harness), "status online published");

        await harness.Service.StopAsync(CancellationToken.None);

        var last = harness.Connection.PublishedTo(StatusTopic)[^1];
        Assert.Equal(new PublishedMessage(StatusTopic, "offline", MqttQos.AtLeastOnce, Retain: true), last);
        Assert.Equal(1, harness.Connection.Disconnects);
        Assert.False(harness.Output.IsConnected);
    }

    [Fact]
    public async Task Stop_WhileTheBrokerIsUnreachable_ReturnsWithoutSendingAnything()
    {
        var harness = new MqttHarness();
        harness.Connection.ConnectFailures = int.MaxValue;

        await harness.Service.StartAsync(CancellationToken.None);
        await harness.RunUntilAsync(() => harness.Connection.Connects.Count >= 2, "a second connect attempt");
        await harness.Service.StopAsync(CancellationToken.None);

        Assert.Empty(harness.Connection.Published);
        Assert.Equal(0, harness.Connection.Disconnects);
    }
}
