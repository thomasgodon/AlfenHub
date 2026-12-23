using System.Text.Json;
using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>
/// Golden tests on the discovery payload. The expectations are written out here, independent of the
/// catalogue: they are the public interface of section 6.1 of the epic.
/// </summary>
public class DiscoveryPayloadBuilderTests
{
    private static readonly ChargerIdentity Identity = new("Alfen NV", "NG910", "00000R000", "6.1.0-4159");
    private static readonly HubInfo Hub = new("AlfenHub", "2.0.0", "https://github.com/thomasgodon/AlfenHub");

    /// <summary>Key suffix, platform, name, unit, device class, state class, enabled by default, diagnostic.</summary>
    public static readonly TheoryData<string, string, string, string?, string?, string?, bool, bool> SocketEntities = new()
    {
        { "real_power_sum", "sensor", "Charging power", "W", "power", "measurement", true, false },
        { "real_energy_delivered_sum", "sensor", "Energy delivered", "kWh", "energy", "total_increasing", true, false },
        { "mode3_state", "sensor", "Charging state", null, "enum", null, true, false },
        { "slave_max_current", "number", "Max current", "A", "current", null, true, false },
        { "actual_applied_max_current", "sensor", "Applied max current", "A", "current", "measurement", true, false },
        { "current_sum", "sensor", "Current sum", "A", "current", "measurement", true, false },
        { "power_factor_sum", "sensor", "Power factor", null, "power_factor", "measurement", true, false },
        { "frequency", "sensor", "Frequency", "Hz", "frequency", "measurement", true, false },
        { "apparent_power_sum", "sensor", "Apparent power", "VA", "apparent_power", "measurement", false, false },
        { "reactive_power_sum", "sensor", "Reactive power", "var", "reactive_power", "measurement", false, false },
        { "real_energy_consumed_sum", "sensor", "Energy consumed", "kWh", "energy", "total_increasing", false, false },
        { "reactive_energy_sum", "sensor", "Reactive energy", "varh", "reactive_energy", "total", false, false },
        { "voltage_l1", "sensor", "Voltage L1", "V", "voltage", "measurement", true, false },
        { "voltage_l2", "sensor", "Voltage L2", "V", "voltage", "measurement", true, false },
        { "voltage_l3", "sensor", "Voltage L3", "V", "voltage", "measurement", true, false },
        { "current_l1", "sensor", "Current L1", "A", "current", "measurement", true, false },
        { "current_l2", "sensor", "Current L2", "A", "current", "measurement", true, false },
        { "current_l3", "sensor", "Current L3", "A", "current", "measurement", true, false },
        { "real_power_l1", "sensor", "Power L1", "W", "power", "measurement", true, false },
        { "real_power_l2", "sensor", "Power L2", "W", "power", "measurement", true, false },
        { "real_power_l3", "sensor", "Power L3", "W", "power", "measurement", true, false },
        { "charge_phases", "sensor", "Charging phases", null, null, null, true, false },
        { "voltage_l1_l2", "sensor", "Voltage L1-L2", "V", "voltage", "measurement", false, false },
        { "voltage_l2_l3", "sensor", "Voltage L2-L3", "V", "voltage", "measurement", false, false },
        { "voltage_l3_l1", "sensor", "Voltage L3-L1", "V", "voltage", "measurement", false, false },
        { "current_n", "sensor", "Current N", "A", "current", "measurement", false, false },
        { "power_factor_l1", "sensor", "Power factor L1", null, "power_factor", "measurement", false, false },
        { "power_factor_l2", "sensor", "Power factor L2", null, "power_factor", "measurement", false, false },
        { "power_factor_l3", "sensor", "Power factor L3", null, "power_factor", "measurement", false, false },
        { "apparent_power_l1", "sensor", "Apparent power L1", "VA", "apparent_power", "measurement", false, false },
        { "apparent_power_l2", "sensor", "Apparent power L2", "VA", "apparent_power", "measurement", false, false },
        { "apparent_power_l3", "sensor", "Apparent power L3", "VA", "apparent_power", "measurement", false, false },
        { "reactive_power_l1", "sensor", "Reactive power L1", "var", "reactive_power", "measurement", false, false },
        { "reactive_power_l2", "sensor", "Reactive power L2", "var", "reactive_power", "measurement", false, false },
        { "reactive_power_l3", "sensor", "Reactive power L3", "var", "reactive_power", "measurement", false, false },
        { "real_energy_delivered_l1", "sensor", "Energy delivered L1", "kWh", "energy", "total_increasing", false, false },
        { "real_energy_delivered_l2", "sensor", "Energy delivered L2", "kWh", "energy", "total_increasing", false, false },
        { "real_energy_delivered_l3", "sensor", "Energy delivered L3", "kWh", "energy", "total_increasing", false, false },
        { "real_energy_consumed_l1", "sensor", "Energy consumed L1", "kWh", "energy", "total_increasing", false, false },
        { "real_energy_consumed_l2", "sensor", "Energy consumed L2", "kWh", "energy", "total_increasing", false, false },
        { "real_energy_consumed_l3", "sensor", "Energy consumed L3", "kWh", "energy", "total_increasing", false, false },
        { "apparent_energy_sum", "sensor", "Apparent energy", "VAh", null, "total_increasing", false, false },
        { "apparent_energy_l1", "sensor", "Apparent energy L1", "VAh", null, "total_increasing", false, false },
        { "apparent_energy_l2", "sensor", "Apparent energy L2", "VAh", null, "total_increasing", false, false },
        { "apparent_energy_l3", "sensor", "Apparent energy L3", "VAh", null, "total_increasing", false, false },
        { "reactive_energy_l1", "sensor", "Reactive energy L1", "varh", "reactive_energy", "total", false, false },
        { "reactive_energy_l2", "sensor", "Reactive energy L2", "varh", "reactive_energy", "total", false, false },
        { "reactive_energy_l3", "sensor", "Reactive energy L3", "varh", "reactive_energy", "total", false, false },
        { "mode3_state_code", "sensor", "Charging state code", null, null, null, false, true },
        { "meter_state", "sensor", "Meter state", null, null, null, false, true },
        { "meter_type", "sensor", "Meter type", null, "enum", null, false, true },
        { "meter_type_code", "sensor", "Meter type code", null, null, null, false, true },
        { "meter_last_value_age", "sensor", "Meter value age", "s", "duration", "measurement", false, true },
        { "operative", "binary_sensor", "Operative", null, null, null, true, true },
        { "safe_current", "sensor", "Safe current", "A", "current", "measurement", true, true },
        { "slave_max_current_valid", "binary_sensor", "Max current setpoint valid", null, null, null, true, true },
        { "slave_max_current_valid_time", "sensor", "Max current setpoint valid time", "s", "duration", "measurement", false, true },
        { "slave_max_current_accounted_for", "binary_sensor", "Max current setpoint in use", null, null, null, true, true }
    };

    private static string Build(
        int socketCount = 1, double? limit = 32, string prefix = "alfenhub", string discoveryPrefix = "homeassistant")
        => DiscoveryPayloadBuilder.Build(
            new DiscoveryInput(Identity, socketCount, limit),
            new MqttTopics(new MqttOptions { TopicPrefix = prefix, DiscoveryPrefix = discoveryPrefix }),
            Hub);

    private static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement;

    private static JsonElement Component(string json, string key) => Root(json).GetProperty("cmps").GetProperty(key);

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.GetString() : null;

    [Fact]
    public void Device_CarriesTheIdFromThePrefix_AndTheChargersIdentity()
    {
        var device = Root(Build()).GetProperty("dev");

        Assert.Equal("alfenhub_charger", Assert.Single(device.GetProperty("ids").EnumerateArray()).GetString());
        Assert.Equal("Alfen charger", device.GetProperty("name").GetString());
        Assert.Equal("Alfen NV", device.GetProperty("mf").GetString());
        Assert.Equal("NG910", device.GetProperty("mdl").GetString());
        Assert.Equal("00000R000", device.GetProperty("sn").GetString());
        Assert.Equal("6.1.0-4159", device.GetProperty("sw").GetString());
    }

    [Fact]
    public void Device_IdHoldsNoSerialNumber_SoReplacingTheChargerKeepsTheEntities()
    {
        var json = Build();

        Assert.DoesNotContain("00000R000", Root(json).GetProperty("dev").GetProperty("ids").GetRawText());
        Assert.All(
            Root(json).GetProperty("cmps").EnumerateObject(),
            component => Assert.DoesNotContain("00000R000", component.Value.GetProperty("unique_id").GetString()));
    }

    [Fact]
    public void Device_LeavesOutWhatTheChargerDidNotReport()
    {
        var json = DiscoveryPayloadBuilder.Build(
            new DiscoveryInput(new ChargerIdentity("", "", "", ""), 1, 32), new MqttTopics(new MqttOptions()), Hub);

        var device = Root(json).GetProperty("dev");
        Assert.Equal(["ids", "name"], device.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public void Origin_NamesTheHubAndItsVersion()
    {
        var origin = Root(Build()).GetProperty("o");

        Assert.Equal("AlfenHub", origin.GetProperty("name").GetString());
        Assert.Equal("2.0.0", origin.GetProperty("sw").GetString());
        Assert.Equal("https://github.com/thomasgodon/AlfenHub", origin.GetProperty("url").GetString());
    }

    [Fact]
    public void Availability_NeedsBothTheHubAndTheCharger()
    {
        var root = Root(Build());

        var topics = root.GetProperty("availability").EnumerateArray()
            .Select(entry => entry.GetProperty("topic").GetString())
            .ToList();
        Assert.Equal(["alfenhub/status", "alfenhub/charger/availability"], topics);
        Assert.Equal("all", root.GetProperty("availability_mode").GetString());
        Assert.Equal("alfenhub/charger/state", root.GetProperty("state_topic").GetString());
    }

    [Fact]
    public void NeverSetsEntityIds()
    {
        var json = Build(socketCount: 2);

        // Home Assistant derives entity ids from the device and entity names; the user may rename them.
        Assert.DoesNotContain("default_entity_id", json);
        Assert.DoesNotContain("object_id", json);
        Assert.DoesNotContain("entity_id", json);
    }

    [Fact]
    public void Components_AreExactlyTheCatalogueKeys()
    {
        var keys = Root(Build()).GetProperty("cmps").EnumerateObject().Select(component => component.Name).ToList();

        Assert.Equal(71, keys.Count);
        Assert.Equal("station_temperature", keys[0]);
        Assert.Equal("station_active_max_current", keys[1]);
        Assert.Equal(
            MqttEntityCatalog.For(1).Select(entity => entity.Key),
            keys);
    }

    [Theory]
    [MemberData(nameof(SocketEntities))]
    public void SocketComponent_MatchesTheCatalogue(
        string suffix, string platform, string name, string? unit, string? deviceClass, string? stateClass,
        bool enabledByDefault, bool diagnostic)
    {
        var key = $"socket1_{suffix}";
        var component = Component(Build(), key);

        Assert.Equal(platform, component.GetProperty("p").GetString());
        Assert.Equal($"alfenhub_charger_{key}", component.GetProperty("unique_id").GetString());
        Assert.Equal(name, component.GetProperty("name").GetString());
        Assert.Equal(unit, Text(component, "unit_of_measurement"));
        Assert.Equal(deviceClass, Text(component, "device_class"));
        Assert.Equal(stateClass, Text(component, "state_class"));
        Assert.Equal($"{{{{ value_json.{key} }}}}", component.GetProperty("value_template").GetString());

        // Enabled is the default and left out; disabled is said explicitly.
        Assert.Equal(
            enabledByDefault,
            !component.TryGetProperty("enabled_by_default", out var enabled) || enabled.GetBoolean());
        Assert.Equal(diagnostic ? "diagnostic" : null, Text(component, "entity_category"));
    }

    [Fact]
    public void StationComponents_MatchTheCatalogue()
    {
        var json = Build();

        var temperature = Component(json, "station_temperature");
        Assert.Equal("sensor", temperature.GetProperty("p").GetString());
        Assert.Equal("alfenhub_charger_station_temperature", temperature.GetProperty("unique_id").GetString());
        Assert.Equal("Controller temperature", temperature.GetProperty("name").GetString());
        Assert.Equal("°C", temperature.GetProperty("unit_of_measurement").GetString());
        Assert.Equal("temperature", temperature.GetProperty("device_class").GetString());
        Assert.Equal("measurement", temperature.GetProperty("state_class").GetString());
        Assert.False(temperature.TryGetProperty("enabled_by_default", out _)); // enabled
        Assert.Equal("diagnostic", temperature.GetProperty("entity_category").GetString());

        var maxCurrent = Component(json, "station_active_max_current");
        Assert.Equal("Station max current", maxCurrent.GetProperty("name").GetString());
        Assert.Equal("A", maxCurrent.GetProperty("unit_of_measurement").GetString());
        Assert.Equal("current", maxCurrent.GetProperty("device_class").GetString());
        Assert.False(maxCurrent.TryGetProperty("enabled_by_default", out _)); // enabled
        Assert.Equal("diagnostic", maxCurrent.GetProperty("entity_category").GetString());
    }

    /// <summary>Key suffix, name, unit, device class.</summary>
    public static readonly TheoryData<string, string, string?, string?> OtherStationEntities = new()
    {
        { "ocpp_state", "OCPP state", null, null },
        { "socket_count", "Number of sockets", null, null },
        { "modbus_table_version", "Modbus table version", null, null },
        { "uptime", "Uptime", "s", "duration" },
        { "time", "Station clock", null, "timestamp" },
        { "time_zone_offset", "Time zone offset", "min", "duration" },
        { "name", "Station name", null, null },
        { "manufacturer", "Manufacturer", null, null },
        { "firmware_version", "Firmware version", null, null },
        { "platform_type", "Platform type", null, null },
        { "serial_number", "Serial number", null, null }
    };

    [Theory]
    [MemberData(nameof(OtherStationEntities))]
    public void TheRestOfTheStation_IsDiagnostic_AndDisabledByDefault(
        string suffix, string name, string? unit, string? deviceClass)
    {
        var key = $"station_{suffix}";
        var component = Component(Build(), key);

        Assert.Equal("sensor", component.GetProperty("p").GetString());
        Assert.Equal($"alfenhub_charger_{key}", component.GetProperty("unique_id").GetString());
        Assert.Equal(name, component.GetProperty("name").GetString());
        Assert.Equal(unit, Text(component, "unit_of_measurement"));
        Assert.Equal(deviceClass, Text(component, "device_class"));
        Assert.Null(Text(component, "state_class"));
        Assert.Equal($"{{{{ value_json.{key} }}}}", component.GetProperty("value_template").GetString());
        Assert.False(component.GetProperty("enabled_by_default").GetBoolean());
        Assert.Equal("diagnostic", component.GetProperty("entity_category").GetString());
    }

    [Fact]
    public void TheValuesAUserLooksAtOrAutomatesOn_AreEnabledByDefault_TheRestIsNot()
    {
        var enabled = Root(Build()).GetProperty("cmps").EnumerateObject()
            .Where(component => !component.Value.TryGetProperty("enabled_by_default", out _))
            .Select(component => component.Name)
            .ToList();

        // 24 of the 71. Written out: Home Assistant applies this only when it first sees an entity,
        // so moving a key in or out of this list is something a user notices.
        Assert.Equal(
            [
                "station_temperature",
                "station_active_max_current",
                "socket1_real_power_sum",
                "socket1_real_energy_delivered_sum",
                "socket1_mode3_state",
                "socket1_slave_max_current",
                "socket1_actual_applied_max_current",
                "socket1_current_sum",
                "socket1_power_factor_sum",
                "socket1_frequency",
                "socket1_voltage_l1",
                "socket1_voltage_l2",
                "socket1_voltage_l3",
                "socket1_current_l1",
                "socket1_current_l2",
                "socket1_current_l3",
                "socket1_real_power_l1",
                "socket1_real_power_l2",
                "socket1_real_power_l3",
                "socket1_charge_phases",
                "socket1_operative",
                "socket1_safe_current",
                "socket1_slave_max_current_valid",
                "socket1_slave_max_current_accounted_for"
            ],
            enabled);
    }

    [Fact]
    public void ChargingState_IsAnEnumSensorWithItsNineOptions()
    {
        var component = Component(Build(), "socket1_mode3_state");

        Assert.Equal("enum", component.GetProperty("device_class").GetString());
        Assert.Equal(
            [
                "disconnected", "connected", "waiting_for_vehicle", "waiting_for_charger", "charging",
                "waiting_for_charger_ventilation", "charging_ventilation", "error", "fault"
            ],
            component.GetProperty("options").EnumerateArray().Select(option => option.GetString()));

        // An enum sensor must not carry a unit or a state class.
        Assert.False(component.TryGetProperty("unit_of_measurement", out _));
        Assert.False(component.TryGetProperty("state_class", out _));
    }

    [Fact]
    public void MeterType_IsAnEnumSensorWithItsFiveOptions()
    {
        var component = Component(Build(), "socket1_meter_type");

        Assert.Equal(
            ["rtu", "tcp_ip", "udp", "p1", "other"],
            component.GetProperty("options").EnumerateArray().Select(option => option.GetString()));
        Assert.False(component.TryGetProperty("unit_of_measurement", out _));
        Assert.False(component.TryGetProperty("state_class", out _));
    }

    [Fact]
    public void Number_HasItsCommandTopic_ItsRange_AndTakesItsStateFromItsOwnKey()
    {
        var number = Component(Build(limit: 16), "socket1_slave_max_current");

        Assert.Equal("number", number.GetProperty("p").GetString());
        Assert.Equal("alfenhub/charger/set/socket1_slave_max_current", number.GetProperty("command_topic").GetString());
        Assert.Equal(0, number.GetProperty("min").GetDouble());
        Assert.Equal(16, number.GetProperty("max").GetDouble());
        Assert.Equal(0.1, number.GetProperty("step").GetDouble());
        Assert.Equal("{{ value_json.socket1_slave_max_current }}", number.GetProperty("value_template").GetString());

        // Never optimistic: no state topic of its own, the shared one applies.
        Assert.False(number.TryGetProperty("state_topic", out _));
        Assert.False(number.TryGetProperty("optimistic", out _));
    }

    [Fact]
    public void Number_IsNotAnnouncedWithoutAUsableLimit()
    {
        var components = Root(Build(socketCount: 2, limit: null)).GetProperty("cmps");

        Assert.False(components.TryGetProperty("socket1_slave_max_current", out _));
        Assert.False(components.TryGetProperty("socket2_slave_max_current", out _));
        // Everything else is still there.
        Assert.True(components.TryGetProperty("socket1_real_power_sum", out _));
        Assert.True(components.TryGetProperty("socket1_slave_max_current_valid", out _));
    }

    [Fact]
    public void BinarySensors_MapTrueFalseAndNull()
    {
        var component = Component(Build(), "socket1_operative");

        // The template renders JSON true / false / null as "True" / "False" / "None" (= unknown).
        Assert.Equal("True", component.GetProperty("payload_on").GetString());
        Assert.Equal("False", component.GetProperty("payload_off").GetString());
        Assert.Equal("{{ value_json.socket1_operative }}", component.GetProperty("value_template").GetString());
    }

    [Theory]
    [InlineData("socket1_charge_phases")]
    [InlineData("socket1_mode3_state_code")]
    [InlineData("socket1_meter_state")]
    [InlineData("socket1_meter_type_code")]
    [InlineData("station_ocpp_state")]
    [InlineData("station_socket_count")]
    [InlineData("station_modbus_table_version")]
    public void PlainIntegerSensors_ExpectANumber_SoNullShowsAsUnknown(string key)
    {
        Assert.Equal(0, Component(Build(), key).GetProperty("suggested_display_precision").GetInt32());
    }

    [Fact]
    public void ASingleSocketStation_HasNoSocket2Entity_AndNoNamePrefix()
    {
        var components = Root(Build(socketCount: 1)).GetProperty("cmps");

        Assert.DoesNotContain(components.EnumerateObject(), component => component.Name.StartsWith("socket2_"));
        Assert.Equal("Charging power", components.GetProperty("socket1_real_power_sum").GetProperty("name").GetString());
    }

    [Fact]
    public void ATwoSocketStation_AnnouncesSocket2_WithTheSameDefaults_AndNamePrefixes()
    {
        var components = Root(Build(socketCount: 2, limit: 32)).GetProperty("cmps");

        Assert.Equal(129, components.EnumerateObject().Count());

        var first = components.GetProperty("socket1_real_power_sum");
        var second = components.GetProperty("socket2_real_power_sum");
        Assert.Equal("Socket 1 charging power", first.GetProperty("name").GetString());
        Assert.Equal("Socket 2 charging power", second.GetProperty("name").GetString());
        Assert.Equal("alfenhub_charger_socket2_real_power_sum", second.GetProperty("unique_id").GetString());
        Assert.Equal("{{ value_json.socket2_real_power_sum }}", second.GetProperty("value_template").GetString());

        Assert.Equal("Socket 2 power L1", components.GetProperty("socket2_real_power_l1").GetProperty("name").GetString());
        Assert.Equal("Socket 1 max current", components.GetProperty("socket1_slave_max_current").GetProperty("name").GetString());

        // Its own number, on its own command topic.
        Assert.Equal(
            "alfenhub/charger/set/socket2_slave_max_current",
            components.GetProperty("socket2_slave_max_current").GetProperty("command_topic").GetString());

        // Station entities are never prefixed.
        Assert.Equal("Controller temperature", components.GetProperty("station_temperature").GetProperty("name").GetString());
    }

    [Fact]
    public void ASecondInstance_WithAnotherPrefix_IsASecondDevice()
    {
        var json = Build(prefix: "alfenhub2");
        var root = Root(json);

        Assert.Equal("alfenhub2_charger", root.GetProperty("dev").GetProperty("ids")[0].GetString());
        Assert.Equal("alfenhub2/charger/state", root.GetProperty("state_topic").GetString());
        Assert.Equal("alfenhub2/status", root.GetProperty("availability")[0].GetProperty("topic").GetString());
        Assert.All(
            root.GetProperty("cmps").EnumerateObject(),
            component => Assert.StartsWith("alfenhub2_charger_", component.Value.GetProperty("unique_id").GetString()));
        Assert.Equal(
            "alfenhub2/charger/set/socket1_slave_max_current",
            Component(json, "socket1_slave_max_current").GetProperty("command_topic").GetString());
    }

    [Fact]
    public void WritesUnitsAndTemplatesReadably()
    {
        var json = Build();

        Assert.Contains("\"unit_of_measurement\":\"°C\"", json);
        Assert.Contains("\"value_template\":\"{{ value_json.socket1_real_power_sum }}\"", json);
    }

    [Fact]
    public void EqualInputs_GiveTheSamePayload()
    {
        Assert.Equal(Build(), Build());
        Assert.Equal(new DiscoveryInput(Identity, 1, 32), new DiscoveryInput(Identity with { }, 1, 32));
        Assert.NotEqual(
            new DiscoveryInput(Identity, 1, 32),
            new DiscoveryInput(Identity with { FirmwareVersion = "6.2.0" }, 1, 32));
    }

    [Theory]
    [InlineData("2.0.0", "2.0.0")]
    [InlineData("2.0.0+3a02660abc", "2.0.0")]
    [InlineData("0.0.0-unstable.g20a67a1+20a67a1", "0.0.0-unstable.g20a67a1")]
    [InlineData("0.0.0-dev+20a67a1c0ffee", "0.0.0-dev")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void HubVersion_IsTheInformationalVersionWithoutItsBuildMetadata(string? informational, string? expected)
    {
        Assert.Equal(expected, AlfenHub.Application.HubVersion.Clean(informational));
    }

    [Fact]
    public void HubInfo_Current_ReportsAVersion()
    {
        Assert.Equal("AlfenHub", HubInfo.Current.Name);
        Assert.False(string.IsNullOrWhiteSpace(HubInfo.Current.Version));
        Assert.DoesNotContain("+", HubInfo.Current.Version);

        // One version for the whole hub: discovery and the dashboard report the same.
        Assert.Equal(AlfenHub.Application.HubVersion.Current, HubInfo.Current.Version);
    }
}
