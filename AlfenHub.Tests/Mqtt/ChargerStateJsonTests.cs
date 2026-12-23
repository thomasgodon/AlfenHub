using System.Text.Json;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class ChargerStateJsonTests
{
    /// <summary>Section 6.1 of the epic: the public interface. A change here is a breaking change.</summary>
    private static readonly string[] SocketKeySuffixes =
    [
        "real_power_sum", "real_energy_delivered_sum", "mode3_state", "slave_max_current",
        "actual_applied_max_current", "current_sum", "power_factor_sum", "frequency",
        "apparent_power_sum", "reactive_power_sum", "real_energy_consumed_sum", "reactive_energy_sum",
        "voltage_l1", "voltage_l2", "voltage_l3", "current_l1", "current_l2", "current_l3",
        "real_power_l1", "real_power_l2", "real_power_l3", "charge_phases",
        "voltage_l1_l2", "voltage_l2_l3", "voltage_l3_l1", "current_n",
        "power_factor_l1", "power_factor_l2", "power_factor_l3",
        "apparent_power_l1", "apparent_power_l2", "apparent_power_l3",
        "reactive_power_l1", "reactive_power_l2", "reactive_power_l3",
        "real_energy_delivered_l1", "real_energy_delivered_l2", "real_energy_delivered_l3",
        "real_energy_consumed_l1", "real_energy_consumed_l2", "real_energy_consumed_l3",
        "apparent_energy_sum", "apparent_energy_l1", "apparent_energy_l2", "apparent_energy_l3",
        "reactive_energy_l1", "reactive_energy_l2", "reactive_energy_l3",
        "mode3_state_code", "meter_state", "meter_type", "meter_type_code", "meter_last_value_age",
        "operative", "safe_current", "slave_max_current_valid",
        "slave_max_current_valid_time", "slave_max_current_accounted_for"
    ];

    private static readonly string[] StationKeys =
    [
        "station_temperature", "station_active_max_current", "station_ocpp_state", "station_socket_count",
        "station_modbus_table_version", "station_uptime", "station_time", "station_time_zone_offset",
        "station_name", "station_manufacturer", "station_firmware_version", "station_platform_type",
        "station_serial_number"
    ];

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static List<string> Keys(string json) => Parse(json).EnumerateObject().Select(property => property.Name).ToList();

    [Fact]
    public void Build_HoldsEveryCatalogueKey_StationFirst_InAFixedOrder()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket());

        var expected = StationKeys.Concat(SocketKeySuffixes.Select(suffix => $"socket1_{suffix}")).ToList();
        Assert.Equal(expected, Keys(json));
    }

    [Fact]
    public void TheValuesThatTickEverySecond_AreExactlyTheVolatileOnes()
    {
        var volatileKeys = MqttEntityCatalog.For(2)
            .Where(entity => entity.Definition.Volatile)
            .Select(entity => entity.Key);

        // Uptime, the station clock, the age of the meter's last value and the setpoint's countdown.
        Assert.Equal(
            [
                "station_uptime", "station_time",
                "socket1_meter_last_value_age", "socket1_slave_max_current_valid_time",
                "socket2_meter_last_value_age", "socket2_slave_max_current_valid_time"
            ],
            volatileKeys);
    }

    [Fact]
    public void BuildStable_DoesNotChangeWhenOnlyTheClocksTick()
    {
        var before = ChargerFactory.CreateSingleSocket();
        var after = ChargerFactory.CreateSingleSocket(
            setpointValidForSeconds: 59,
            uptimeSeconds: 180_001,
            stationTimeOffsetSeconds: 1,
            meterValueAgeSeconds: 0.9);

        Assert.NotEqual(ChargerStateJson.Build(before), ChargerStateJson.Build(after));
        Assert.Equal(ChargerStateJson.BuildStable(before), ChargerStateJson.BuildStable(after));
    }

    [Fact]
    public void Build_WritesTheStationValues()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket());
        var root = Parse(json);

        Assert.Equal(2, root.GetProperty("station_ocpp_state").GetInt32());
        Assert.Equal(1, root.GetProperty("station_socket_count").GetInt32());
        Assert.Equal(1, root.GetProperty("station_modbus_table_version").GetInt32());
        Assert.Equal(180_000, root.GetProperty("station_uptime").GetInt32()); // s
        Assert.Equal(120, root.GetProperty("station_time_zone_offset").GetInt32()); // min
        Assert.Equal("ALF_1000", root.GetProperty("station_name").GetString());
        Assert.Equal("Alfen NV", root.GetProperty("station_manufacturer").GetString());
        Assert.Equal("6.1.0-4159", root.GetProperty("station_firmware_version").GetString());
        Assert.Equal("NG910", root.GetProperty("station_platform_type").GetString());
        Assert.Equal("00000R000", root.GetProperty("station_serial_number").GetString());

        // ISO 8601 with the station's offset, the "+" not escaped.
        Assert.Contains("\"station_time\":\"2026-06-26T14:30:00+02:00\",", json);
    }

    [Fact]
    public void Build_WritesWhatTheStationDidNotReportAsNull()
    {
        // No product identification at all: empty texts and no valid date.
        var charger = Charger.FromSnapshot(null, null, 0, 1, []);

        var root = Parse(ChargerStateJson.Build(charger));

        string[] unknown =
        [
            "station_time", "station_name", "station_manufacturer", "station_firmware_version",
            "station_platform_type", "station_serial_number"
        ];
        foreach (var key in unknown)
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty(key).ValueKind);
        }
    }

    [Fact]
    public void Build_WritesTheSetpointsValidTimeInWholeSeconds()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket());

        Assert.Contains("\"socket1_slave_max_current_valid_time\":60,", json);
    }

    [Fact]
    public void BuildStable_IsTheStateWithoutItsVolatileValues()
    {
        var charger = ChargerFactory.CreateDualSocket();
        var volatileKeys = MqttEntityCatalog.For(2)
            .Where(entity => entity.Definition.Volatile)
            .Select(entity => entity.Key)
            .ToList();

        var all = Keys(ChargerStateJson.Build(charger));
        var stable = Keys(ChargerStateJson.BuildStable(charger));

        Assert.Contains("socket1_slave_max_current_valid_time", volatileKeys);
        Assert.Contains("socket2_slave_max_current_valid_time", volatileKeys);
        Assert.Equal(all.Except(volatileKeys), stable);
    }

    [Fact]
    public void BuildStable_DoesNotChangeWhenOnlyAVolatileValueChanges()
    {
        var before = ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 60);
        var after = ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 59);

        Assert.NotEqual(ChargerStateJson.Build(before), ChargerStateJson.Build(after));
        Assert.Equal(ChargerStateJson.BuildStable(before), ChargerStateJson.BuildStable(after));
    }

    [Fact]
    public void BuildStable_ChangesWhenTheSetpointExpires()
    {
        // The valid time itself is volatile, but "valid" is not: the fall-back is never missed.
        var before = ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 1);
        var after = ChargerFactory.CreateSingleSocket(setpointValidForSeconds: 0);

        Assert.NotEqual(ChargerStateJson.BuildStable(before), ChargerStateJson.BuildStable(after));
    }

    [Fact]
    public void Build_IsTheSameTextForTheSameReadings()
    {
        var first = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket());
        var second = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket());

        Assert.Equal(first, second);
    }

    [Fact]
    public void Build_WritesEnergyInKilowattHoursWithThreeDecimals()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket(realEnergyDelivered: 1234d));

        Assert.Contains("\"socket1_real_energy_delivered_sum\":1.234,", json);
    }

    [Fact]
    public void Build_RoundsEnergyToThreeDecimals()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket(realEnergyDelivered: 1234567.4999d));

        Assert.Contains("\"socket1_real_energy_delivered_sum\":1234.567,", json);
    }

    [Fact]
    public void Build_WritesTheChargingStateAsTextAndAsCode()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket(mode3State: Mode3State.C2));

        Assert.Contains("\"socket1_mode3_state\":\"charging\",", json);
        Assert.Contains("\"socket1_mode3_state_code\":5,", json);
    }

    [Theory]
    [InlineData(Mode3State.A, "disconnected", 1)]
    [InlineData(Mode3State.B1, "connected", 2)]
    [InlineData(Mode3State.B2, "waiting_for_vehicle", 3)]
    [InlineData(Mode3State.C1, "waiting_for_charger", 4)]
    [InlineData(Mode3State.C2, "charging", 5)]
    [InlineData(Mode3State.D1, "waiting_for_charger_ventilation", 6)]
    [InlineData(Mode3State.D2, "charging_ventilation", 7)]
    [InlineData(Mode3State.E, "error", 8)]
    [InlineData(Mode3State.F, "fault", 9)]
    public void Build_ChargingStateValuesArePublicInterface(Mode3State state, string text, int code)
    {
        var root = Parse(ChargerStateJson.Build(ChargerFactory.CreateSingleSocket(mode3State: state)));

        Assert.Equal(text, root.GetProperty("socket1_mode3_state").GetString());
        Assert.Equal(code, root.GetProperty("socket1_mode3_state_code").GetInt32());
        Assert.Equal(text, Mode3StateNames.Options[code - 1]);
    }

    [Fact]
    public void Build_WritesPowerAsAWholeNumber()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateSingleSocket(realPower: 3680.4f));

        Assert.Contains("\"socket1_real_power_sum\":3680,", json);
    }

    [Fact]
    public void Build_WritesACurrentWithOneDecimal_NotTheFloatNoise()
    {
        // (double)16.1f is 16.100000381469727: round after widening.
        var json = ChargerStateJson.Build(
            ChargerFactory.CreateSingleSocket(slaveMaxCurrent: 16.1f, actualAppliedMaxCurrent: 15.96f));

        Assert.Contains("\"socket1_slave_max_current\":16.1,", json);
        Assert.Contains("\"socket1_actual_applied_max_current\":16,", json);
    }

    [Fact]
    public void Build_UsesTheUnitsAndDecimalsOfTheCatalogue()
    {
        var root = Parse(ChargerStateJson.Build(ChargerFactory.CreateSingleSocket()));

        Assert.Equal(22, root.GetProperty("station_temperature").GetInt32()); // 21.5 °C, whole
        Assert.Equal(32, root.GetProperty("station_active_max_current").GetDouble());
        Assert.Equal(16, root.GetProperty("socket1_current_sum").GetDouble());
        Assert.Equal(0.98, root.GetProperty("socket1_power_factor_sum").GetDouble());
        Assert.Equal(50, root.GetProperty("socket1_frequency").GetDouble());
        Assert.Equal(3730, root.GetProperty("socket1_apparent_power_sum").GetInt32());
        Assert.Equal(20, root.GetProperty("socket1_reactive_power_sum").GetInt32());
        Assert.Equal(0, root.GetProperty("socket1_real_energy_consumed_sum").GetDouble());
        Assert.Equal(12, root.GetProperty("socket1_reactive_energy_sum").GetInt32());
        Assert.Equal(230, root.GetProperty("socket1_voltage_l1").GetInt32());
        Assert.Equal(231, root.GetProperty("socket1_voltage_l2").GetInt32());
        Assert.Equal(229, root.GetProperty("socket1_voltage_l3").GetInt32());
        Assert.Equal(5.3, root.GetProperty("socket1_current_l1").GetDouble());
        Assert.Equal(1227, root.GetProperty("socket1_real_power_l1").GetInt32());
        Assert.Equal(3, root.GetProperty("socket1_charge_phases").GetInt32());
        Assert.Equal(5, root.GetProperty("socket1_meter_state").GetInt32());
        Assert.True(root.GetProperty("socket1_operative").GetBoolean());
        Assert.Equal(6, root.GetProperty("socket1_safe_current").GetDouble());
        Assert.True(root.GetProperty("socket1_slave_max_current_valid").GetBoolean());
        Assert.True(root.GetProperty("socket1_slave_max_current_accounted_for").GetBoolean());
    }

    [Fact]
    public void Build_WritesTheRestOfTheMeter_InTheUnitsAndDecimalsOfTheCatalogue()
    {
        var root = Parse(ChargerStateJson.Build(
            ChargerFactory.CreateSingleSocket(realPower: 3600f, realEnergyDelivered: 3000d)));

        Assert.Equal(400, root.GetProperty("socket1_voltage_l1_l2").GetInt32());
        Assert.Equal(401, root.GetProperty("socket1_voltage_l2_l3").GetInt32());
        Assert.Equal(399, root.GetProperty("socket1_voltage_l3_l1").GetInt32());
        Assert.Equal(0.2, root.GetProperty("socket1_current_n").GetDouble());
        Assert.Equal(0.98, root.GetProperty("socket1_power_factor_l1").GetDouble());
        Assert.Equal(0.97, root.GetProperty("socket1_power_factor_l2").GetDouble());
        Assert.Equal(0.99, root.GetProperty("socket1_power_factor_l3").GetDouble());
        Assert.Equal(1220, root.GetProperty("socket1_apparent_power_l1").GetInt32()); // VA, whole
        Assert.Equal(7, root.GetProperty("socket1_reactive_power_l2").GetInt32());    // var, whole
        Assert.Equal(6, root.GetProperty("socket1_reactive_power_l3").GetInt32());
        Assert.Equal(1, root.GetProperty("socket1_real_energy_delivered_l1").GetDouble()); // kWh
        Assert.Equal(0, root.GetProperty("socket1_real_energy_consumed_l3").GetDouble());
        Assert.Equal(30, root.GetProperty("socket1_apparent_energy_sum").GetInt32());  // VAh, whole
        Assert.Equal(10, root.GetProperty("socket1_apparent_energy_l2").GetInt32());
        Assert.Equal(4, root.GetProperty("socket1_reactive_energy_l1").GetInt32());    // varh, whole
        Assert.Equal(0.3, root.GetProperty("socket1_meter_last_value_age").GetDouble()); // 250 ms
    }

    [Theory]
    [InlineData(MeterType.Rtu, "rtu", 0)]
    [InlineData(MeterType.TcpIp, "tcp_ip", 1)]
    [InlineData(MeterType.Udp, "udp", 2)]
    [InlineData(MeterType.P1, "p1", 3)]
    [InlineData(MeterType.Other, "other", 4)]
    public void Build_MeterTypeValuesArePublicInterface(MeterType type, string text, int code)
    {
        var known = ChargerFactory.CreateSingleSocket().Sockets.Single();
        var socket = new Socket(known.Id, known.EnergyMeasurements with { MeterType = type }, known.Status);
        var charger = Charger.FromSnapshot(new ElectricCurrent(16f), new Temperature(20f), 0, 1, [socket]);

        var root = Parse(ChargerStateJson.Build(charger));

        Assert.Equal(text, root.GetProperty("socket1_meter_type").GetString());
        Assert.Equal(code, root.GetProperty("socket1_meter_type_code").GetInt32());
        Assert.Equal(text, MeterTypeNames.Options[code]);
    }

    [Fact]
    public void Build_WritesAnUnknownValueAsNull_NeverZero()
    {
        var root = Parse(ChargerStateJson.Build(ChargerFactory.CreateSingleSocketWithUnknownReadings()));

        string[] unknown =
        [
            "station_temperature", "station_active_max_current",
            "socket1_real_power_sum", "socket1_real_energy_delivered_sum", "socket1_mode3_state",
            "socket1_mode3_state_code", "socket1_slave_max_current", "socket1_actual_applied_max_current",
            "socket1_current_sum", "socket1_power_factor_sum", "socket1_frequency",
            "socket1_apparent_power_sum", "socket1_reactive_power_sum", "socket1_real_energy_consumed_sum",
            "socket1_reactive_energy_sum", "socket1_voltage_l1", "socket1_voltage_l2", "socket1_voltage_l3",
            "socket1_current_l1", "socket1_current_l2", "socket1_current_l3",
            "socket1_real_power_l1", "socket1_real_power_l2", "socket1_real_power_l3", "socket1_safe_current",
            "socket1_voltage_l1_l2", "socket1_voltage_l2_l3", "socket1_voltage_l3_l1", "socket1_current_n",
            "socket1_power_factor_l1", "socket1_power_factor_l2", "socket1_power_factor_l3",
            "socket1_apparent_power_l1", "socket1_apparent_power_l2", "socket1_apparent_power_l3",
            "socket1_reactive_power_l1", "socket1_reactive_power_l2", "socket1_reactive_power_l3",
            "socket1_real_energy_delivered_l1", "socket1_real_energy_delivered_l2", "socket1_real_energy_delivered_l3",
            "socket1_real_energy_consumed_l1", "socket1_real_energy_consumed_l2", "socket1_real_energy_consumed_l3",
            "socket1_apparent_energy_sum", "socket1_apparent_energy_l1", "socket1_apparent_energy_l2",
            "socket1_apparent_energy_l3", "socket1_reactive_energy_l1", "socket1_reactive_energy_l2",
            "socket1_reactive_energy_l3"
        ];

        foreach (var key in unknown)
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty(key).ValueKind);
        }
    }

    [Fact]
    public void Build_APhaseTheMeterDoesNotReportIsNull_TheOthersAreNot()
    {
        var known = ChargerFactory.CreateSingleSocket().Sockets.Single();
        var singlePhase = new Socket(
            known.Id,
            known.EnergyMeasurements with { VoltageL2N = null, VoltageL3N = null, CurrentL2 = null, RealPowerL3 = null },
            known.Status);
        var charger = Charger.FromSnapshot(new ElectricCurrent(16f), new Temperature(20f), 0, 1, [singlePhase]);

        var root = Parse(ChargerStateJson.Build(charger));

        Assert.Equal(230, root.GetProperty("socket1_voltage_l1").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("socket1_voltage_l2").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("socket1_voltage_l3").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("socket1_current_l2").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("socket1_real_power_l3").ValueKind);
        Assert.Equal(3680, root.GetProperty("socket1_real_power_sum").GetInt32());
    }

    [Fact]
    public void Build_ASingleSocketStationHasNoSocket2Keys()
    {
        var keys = Keys(ChargerStateJson.Build(ChargerFactory.CreateSingleSocket()));

        Assert.DoesNotContain(keys, key => key.StartsWith("socket2_"));
    }

    [Fact]
    public void Build_ATwoSocketStationAddsTheSocket2Keys()
    {
        var json = ChargerStateJson.Build(ChargerFactory.CreateDualSocket());
        var root = Parse(json);

        var expected = StationKeys
            .Concat(SocketKeySuffixes.Select(suffix => $"socket1_{suffix}"))
            .Concat(SocketKeySuffixes.Select(suffix => $"socket2_{suffix}"))
            .ToList();
        Assert.Equal(expected, Keys(json));
        Assert.Equal(1840, root.GetProperty("socket2_real_power_sum").GetInt32());
        Assert.Equal("connected", root.GetProperty("socket2_mode3_state").GetString());
        Assert.Equal(0.567, root.GetProperty("socket2_real_energy_delivered_sum").GetDouble());
    }

    [Fact]
    public void Build_WhenTheReadOfSocket2Failed_ItsKeysStayInTheJsonAsNull()
    {
        // The station reports two sockets, but only socket 1 could be read this cycle.
        var socket1 = ChargerFactory.CreateSingleSocket().Sockets.Single();
        var charger = Charger.FromSnapshot(new ElectricCurrent(32f), new Temperature(20f), 0, totalSockets: 2, [socket1]);

        var root = Parse(ChargerStateJson.Build(charger));

        Assert.Equal(3680, root.GetProperty("socket1_real_power_sum").GetInt32());
        foreach (var suffix in SocketKeySuffixes)
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty($"socket2_{suffix}").ValueKind);
        }
    }

    [Fact]
    public void Catalogue_KeysAreUniqueAndSnakeCase()
    {
        var keys = MqttEntityCatalog.For(2).Select(entity => entity.Key).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, key => Assert.Matches("^[a-z0-9]+(_[a-z0-9]+)*$", key));
    }

    [Fact]
    public void Catalogue_SocketCountFollowsTheStation()
    {
        Assert.Equal(1, MqttEntityCatalog.SocketCount(ChargerFactory.CreateSingleSocket()));
        Assert.Equal(2, MqttEntityCatalog.SocketCount(ChargerFactory.CreateDualSocket()));

        // Never fewer than one socket, never more than an Alfen station has - whatever the register says.
        var none = Charger.FromSnapshot(null, null, 0, totalSockets: 0, []);
        var nonsense = Charger.FromSnapshot(null, null, 0, totalSockets: ushort.MaxValue, []);
        Assert.Equal(1, MqttEntityCatalog.SocketCount(none));
        Assert.Equal(2, MqttEntityCatalog.SocketCount(nonsense));
    }
}
