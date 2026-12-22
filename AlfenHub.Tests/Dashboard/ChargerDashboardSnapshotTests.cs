using AlfenHub.Application.Charging.Notifications;
using AlfenHub.Application.Dashboard;
using AlfenHub.Application.Dashboard.Notifications;
using AlfenHub.Application.Dashboard.Options;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Dashboard;

public class ChargerDashboardSnapshotTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 6, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<OutputStatusDto> NoOutputs = [];

    [Fact]
    public void FromCharger_MapsTheOutputStatuses()
    {
        IReadOnlyList<OutputStatusDto> outputs =
        [
            new("KNX", Enabled: false, Connected: false),
            new("MQTT", Enabled: true, Connected: true)
        ];

        var snapshot = DashboardSnapshot.FromCharger(ChargerFactory.CreateSingleSocket(), outputs, Timestamp);

        Assert.Equal(outputs, snapshot.Outputs);
    }

    [Fact]
    public void FromCharger_CarriesTheHubsOwnVersion()
    {
        var snapshot = DashboardSnapshot.FromCharger(ChargerFactory.CreateSingleSocket(), NoOutputs, Timestamp);

        Assert.Equal(AlfenHub.Application.HubVersion.Current, snapshot.HubVersion);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.HubVersion));
    }

    [Theory]
    [InlineData(false, false, false, false)] // disabled
    [InlineData(true, false, true, false)]   // enabled, not connected yet
    [InlineData(true, true, true, true)]     // connected
    [InlineData(false, true, false, false)]  // a disabled output is never shown as connected
    public void OutputStatus_HasThreeStates(bool isEnabled, bool isConnected, bool enabled, bool connected)
    {
        var output = new FakeChargerOutput { Name = "MQTT", IsEnabled = isEnabled, IsConnected = isConnected };

        Assert.Equal(new OutputStatusDto("MQTT", enabled, connected), OutputStatusDto.From(output));
    }

    [Fact]
    public async Task Handler_PublishesTheStatusOfEveryOutput_InRegistrationOrder()
    {
        var broadcaster = new ChargerSnapshotBroadcaster();
        var handler = new ChargerStateRefreshedDashboardHandler(
            broadcaster,
            [
                new FakeChargerOutput { Name = "KNX", IsEnabled = false },
                new FakeChargerOutput { Name = "MQTT", IsEnabled = true, IsConnected = true }
            ],
            Microsoft.Extensions.Options.Options.Create(new DashboardOptions { Enabled = true }));

        await handler.Handle(
            new ChargerStateRefreshedNotification(ChargerFactory.CreateSingleSocket()), CancellationToken.None);

        // What the page reads: camelCase, one entry per output.
        Assert.Contains(
            "\"outputs\":[{\"name\":\"KNX\",\"enabled\":false,\"connected\":false},{\"name\":\"MQTT\",\"enabled\":true,\"connected\":true}]",
            broadcaster.Latest);
        Assert.DoesNotContain("knxEnabled", broadcaster.Latest);
    }

    [Fact]
    public void FromCharger_MapsStationAndSocketReadings()
    {
        var charger = ChargerFactory.CreateSingleSocket(
            currentSum: 16f,
            realPower: 3680f,
            mode3State: Mode3State.C2,
            slaveMaxCurrent: 10f);

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Equal(Timestamp, snapshot.Timestamp);
        Assert.Equal(32f, snapshot.StationActiveMaxCurrentA);
        Assert.Equal(21.5f, snapshot.TemperatureC);
        Assert.Equal((ushort)1, snapshot.TotalSockets);

        var socket = Assert.Single(snapshot.Sockets);
        Assert.Equal(1, socket.Id);
        Assert.Equal(16f, socket.CurrentSum);
        Assert.Equal(3680f, socket.RealPowerSum);
        Assert.Equal(230f, socket.VoltageL1N);
        Assert.Equal("C2", socket.Mode3State);
        Assert.Equal(10f, socket.SlaveMaxCurrentA);
        Assert.Equal(60d, socket.SlaveMaxCurrentValidForSeconds);
        Assert.Equal((ushort)3, socket.ChargePhases);
        Assert.Equal("Rtu", socket.MeterType);
        Assert.Equal(3680f / 3f, socket.RealPowerL1);
    }

    [Fact]
    public void FromCharger_MapsProductIdentification()
    {
        var charger = ChargerFactory.CreateSingleSocket();

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Equal("ALF_1000", snapshot.Name);
        Assert.Equal("Alfen NV", snapshot.Manufacturer);
        Assert.Equal((short)1, snapshot.ModbusTableVersion);
        Assert.Equal("NG910", snapshot.PlatformType);
        Assert.Equal("00000R000", snapshot.SerialNumber);
        Assert.Equal(ChargerFactory.StationTime, snapshot.StationTime);
        Assert.Equal(TimeSpan.FromHours(50).TotalSeconds, snapshot.UptimeSeconds);
        Assert.Equal(120, snapshot.TimeZoneOffsetMinutes);
    }

    [Fact]
    public void FromCharger_MapsBothSockets()
    {
        var charger = ChargerFactory.CreateDualSocket();

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Equal(2, snapshot.Sockets.Count);
        Assert.Equal(2, snapshot.Sockets[1].Id);
        Assert.Equal("B1", snapshot.Sockets[1].Mode3State);
    }

    [Fact]
    public void FromCharger_ConvertsEnergyWattHoursToKilowattHours()
    {
        var charger = ChargerFactory.CreateSingleSocket(realEnergyDelivered: 1234d);

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Equal(1.234d, Assert.Single(snapshot.Sockets).RealEnergyDeliveredKwh);
    }

    [Fact]
    public void FromCharger_MapsUnknownValuesToNull()
    {
        var charger = ChargerFactory.CreateSingleSocketWithUnknownReadings();

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Null(snapshot.StationActiveMaxCurrentA);
        Assert.Null(snapshot.TemperatureC);

        var socket = Assert.Single(snapshot.Sockets);
        Assert.Null(socket.VoltageL1N);
        Assert.Null(socket.CurrentSum);
        Assert.Null(socket.RealPowerSum);
        Assert.Null(socket.PowerFactorSum);
        Assert.Null(socket.Frequency);
        Assert.Null(socket.RealEnergyDeliveredKwh);
        Assert.Null(socket.ReactiveEnergyKvarh);
        Assert.Null(socket.Mode3State);
        Assert.Null(socket.SlaveMaxCurrentA);
        Assert.Null(socket.ActualAppliedMaxCurrentA);
        Assert.Null(socket.ActiveLoadBalancingSafeCurrentA);
    }

    [Fact]
    public void FromCharger_SerializesUnknownValuesAsJsonNull()
    {
        var charger = ChargerFactory.CreateSingleSocketWithUnknownReadings();
        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        var json = System.Text.Json.JsonSerializer.Serialize(
            snapshot, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        // The page renders null as "—".
        Assert.Contains("\"temperatureC\":null", json);
        Assert.Contains("\"realPowerSum\":null", json);
        Assert.Contains("\"mode3State\":null", json);
    }

    [Fact]
    public void FromCharger_WithNoSockets_ProducesEmptySocketList()
    {
        var charger = Charger.FromSnapshot(
            stationActiveMaxCurrent: new ElectricCurrent(32f),
            temperature: new Temperature(20f),
            ocppState: 0,
            totalSockets: 0,
            sockets: []);

        var snapshot = DashboardSnapshot.FromCharger(charger, NoOutputs, Timestamp);

        Assert.Empty(snapshot.Sockets);
    }
}
