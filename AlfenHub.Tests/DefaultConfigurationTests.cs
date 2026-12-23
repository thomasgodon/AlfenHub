using AlfenHub.Application.Abstractions;
using AlfenHub.Application.Charging;
using AlfenHub.Application.Charging.Notifications;
using AlfenHub.Application.Control;
using AlfenHub.Application.Dashboard;
using AlfenHub.Application.Dashboard.Options;
using AlfenHub.Application.Extensions;
using AlfenHub.Infrastructure.Extensions;
using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AlfenHub.Tests;

/// <summary>
/// The hub as the host wires it, with the configuration a new user starts from. MQTT is the
/// default output (on, waiting for a broker host); every other output is off. With the committed
/// <c>appsettings.json</c> - or with no configuration at all - a reading must still reach every
/// handler: one output that cannot even be built would stop them all.
/// </summary>
public class DefaultConfigurationTests
{
    private static IConfiguration CommittedAppSettings()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "AlfenHub.sln")))
        {
            folder = folder.Parent;
        }

        Assert.True(folder is not null, "AlfenHub.sln not found above the test output folder.");
        return new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(folder!.FullName, "AlfenHub", "appsettings.json"), optional: false)
            .Build();
    }

    private static IConfiguration InMemory(params (string Key, string Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();

    /// <summary>The same registrations as <c>Program.cs</c>, minus the worker and Kestrel.</summary>
    private static ServiceProvider BuildHub(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.Configure<ChargerPollingOptions>(configuration.GetSection("AlfenModbusOptions"));
        services.Configure<ChargerControlOptions>(configuration.GetSection("AlfenModbusOptions"));
        services.Configure<DashboardOptions>(configuration.GetSection(nameof(DashboardOptions)));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public static TheoryData<string> Configurations => new() { "committed", "empty", "knx-keys-empty" };

    private static IConfiguration Configuration(string name) => name switch
    {
        "committed" => CommittedAppSettings(),
        "empty" => InMemory(),
        // What docker-compose.yml passes for an unused KNX output.
        _ => InMemory(
            ("KnxOptions:Enabled", "false"),
            ("KnxOptions:Host", ""),
            ("KnxOptions:Port", "3671"),
            ("KnxOptions:IndividualAddress", ""))
    };

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task EveryOutputCanBeBuilt_AndNoneRunsWithoutItsHost(string configuration)
    {
        await using var hub = BuildHub(Configuration(configuration));

        var outputs = hub.GetServices<IChargerOutput>().ToList();

        // KNX is off. MQTT is switched on by default, but has no broker yet: it does not run either.
        Assert.Equal(["KNX", "MQTT"], outputs.Select(output => output.Name));
        Assert.All(outputs, output => Assert.False(output.IsEnabled));
        Assert.All(outputs, output => Assert.False(output.IsConnected));

        // Switched on is another matter: MQTT is, which is what puts it on the dashboard.
        Assert.Equal([false, true], outputs.Select(output => output.IsSwitchedOn));
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task MqttIsTheDefaultOutput_OnByDefault_KnxIsOff(string configuration)
    {
        await using var hub = BuildHub(Configuration(configuration));

        Assert.True(hub.GetRequiredService<Microsoft.Extensions.Options.IOptions<MqttOptions>>().Value.Enabled);
        Assert.False(hub.GetServices<IChargerOutput>().Single(output => output.Name == "KNX").IsEnabled);
    }

    [Fact]
    public async Task AHost_IsAllTheMqttOutputNeeds()
    {
        await using var hub = BuildHub(InMemory(("MqttOptions:Host", "mqtt.example.com")));

        var outputs = hub.GetServices<IChargerOutput>().ToList();

        Assert.True(outputs.Single(output => output.Name == "MQTT").IsEnabled);
        Assert.False(outputs.Single(output => output.Name == "KNX").IsEnabled);
    }

    [Fact]
    public async Task MqttCanBeSwitchedOff()
    {
        await using var hub = BuildHub(InMemory(
            ("MqttOptions:Enabled", "false"),
            ("MqttOptions:Host", "mqtt.example.com")));

        Assert.False(hub.GetServices<IChargerOutput>().Single(output => output.Name == "MQTT").IsEnabled);
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task AReading_ReachesTheDashboard_WithNoOutputRunning(string configuration)
    {
        await using var hub = BuildHub(Configuration(configuration));

        // What the polling loop does with every reading.
        var charger = ChargerFactory.CreateSingleSocket();
        hub.GetRequiredService<IMaxCurrentLimit>().Observe(charger);
        await hub.GetRequiredService<IPublisher>().Publish(new ChargerStateRefreshedNotification(charger));

        var latest = hub.GetRequiredService<IChargerSnapshotBroadcaster>().Latest;
        Assert.NotNull(latest);
        // A reading says nothing about the outputs: that is the status.
        Assert.DoesNotContain("\"outputs\"", latest);
    }

    /// <summary>What <c>GET /api/status</c> answers, from the hub's real wiring.</summary>
    private static string Status(ServiceProvider hub)
        => DashboardStatus.From(
            hub.GetRequiredService<IChargerConnectionStatus>(), hub.GetServices<IChargerOutput>()).ToJson();

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task TheDashboard_ShowsMqttAsNotConfigured_UntilItHasABrokerHost(string configuration)
    {
        await using var hub = BuildHub(Configuration(configuration));

        // Nothing polled yet; MQTT is switched on without a broker; KNX is off and not shown.
        Assert.Equal(
            "{\"source\":{\"name\":\"Modbus\",\"connected\":false}," +
            "\"outputs\":[{\"name\":\"MQTT\",\"configured\":false,\"connected\":false}]}",
            Status(hub));
    }

    [Fact]
    public async Task TheDashboard_ShowsOnlyTheOutputsThatAreSwitchedOn()
    {
        await using var hub = BuildHub(InMemory(("MqttOptions:Host", "mqtt.example.com")));

        // MQTT has its broker host (not connected: nothing runs the publisher here); KNX is off.
        Assert.Equal(
            "{\"source\":{\"name\":\"Modbus\",\"connected\":false}," +
            "\"outputs\":[{\"name\":\"MQTT\",\"configured\":true,\"connected\":false}]}",
            Status(hub));
    }

    [Fact]
    public async Task TheDashboard_ShowsNoOutput_WhenEveryOutputIsSwitchedOff()
    {
        await using var hub = BuildHub(InMemory(
            ("MqttOptions:Enabled", "false"),
            ("MqttOptions:Host", "mqtt.example.com")));

        Assert.Equal("{\"source\":{\"name\":\"Modbus\",\"connected\":false},\"outputs\":[]}", Status(hub));
    }

    [Fact]
    public async Task TheDashboard_ShowsKnxBeforeMqtt_WhenBothAreSwitchedOn()
    {
        await using var hub = BuildHub(InMemory(
            ("KnxOptions:Enabled", "true"),
            ("KnxOptions:Host", "knx.example.lan"),
            ("MqttOptions:Host", "mqtt.example.com")));

        Assert.Equal(
            "{\"source\":{\"name\":\"Modbus\",\"connected\":false}," +
            "\"outputs\":[{\"name\":\"KNX\",\"configured\":true,\"connected\":false}," +
            "{\"name\":\"MQTT\",\"configured\":true,\"connected\":false}]}",
            Status(hub));
    }

    [Fact]
    public async Task TheStatus_FollowsThePollingLoopsReport()
    {
        await using var hub = BuildHub(InMemory());

        // What the polling loop does after a poll that was answered.
        hub.GetRequiredService<IChargerConnectionStatus>().Report(answered: true);

        Assert.StartsWith("{\"source\":{\"name\":\"Modbus\",\"connected\":true}", Status(hub));
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task TheLongRunningParts_CanBeBuilt(string configuration)
    {
        await using var hub = BuildHub(Configuration(configuration));

        Assert.NotNull(hub.GetRequiredService<ChargerPollingService>());
        Assert.Contains(hub.GetServices<IHostedService>(), service => service is MqttPublisherService);

        // One session per broker connection, created by the container: its constructor must resolve.
        var createSession = hub.GetRequiredService<Func<MqttSession>>();
        Assert.NotSame(createSession(), createSession());
    }

    [Fact]
    public async Task TheCommittedAppSettings_HoldNoHostAndNoLimit()
    {
        var configuration = CommittedAppSettings();
        await using var hub = BuildHub(configuration);

        // No real host or secret is baked in, and the limit comes from the station unless it is set.
        Assert.Equal("", configuration["AlfenModbusOptions:Host"]);
        Assert.Equal("", configuration["MqttOptions:Host"]);
        Assert.Equal("", configuration["MqttOptions:Password"]);
        Assert.Equal("", configuration["KnxOptions:Host"]);
        Assert.Null(hub.GetRequiredService<IMaxCurrentLimit>().Amperes);
    }

    [Fact]
    public async Task AKnxOutput_ThatIsEnabled_StillBuildsWithoutAnIndividualAddress()
    {
        await using var hub = BuildHub(InMemory(
            ("KnxOptions:Enabled", "true"),
            ("KnxOptions:Host", "knx.example.lan"),
            ("KnxOptions:IndividualAddress", ""),
            ("KnxOptions:ReadGroupAddresses:Socket1.RealPowerSum", "1/2/3"),
            ("KnxOptions:ReadGroupAddresses:Socket1.CurrentSum", "")));

        var knx = hub.GetServices<IChargerOutput>().Single(output => output.Name == "KNX");

        Assert.True(knx.IsSwitchedOn);
        Assert.True(knx.IsEnabled);
        Assert.False(knx.IsConnected);
    }
}
