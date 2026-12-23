using System.Globalization;
using AlfenHub.Domain.Charging;

namespace AlfenHub.Infrastructure.Mqtt;

internal enum MqttPlatform
{
    Sensor,
    BinarySensor,
    Number
}

/// <summary>
/// One row of the entity catalogue: everything the state JSON and the Home Assistant discovery
/// payload need to know about one value. Exactly one of <see cref="StationValue"/> and
/// <see cref="SocketValue"/> is set.
/// </summary>
internal sealed record MqttEntityDefinition
{
    /// <summary>The key without its <c>station_</c> / <c>socket1_</c> prefix. Public interface: never rename.</summary>
    public required string KeySuffix { get; init; }

    public MqttPlatform Platform { get; init; } = MqttPlatform.Sensor;

    /// <summary>Short, sentence case, without the device name ("Charging power").</summary>
    public required string Name { get; init; }

    public string? Unit { get; init; }
    public string? DeviceClass { get; init; }
    public string? StateClass { get; init; }

    /// <summary>The main values are enabled; the rest is offered but disabled by default.</summary>
    public bool EnabledByDefault { get; init; }

    /// <summary>Technical values go under "Diagnostic" in Home Assistant.</summary>
    public bool Diagnostic { get; init; }

    /// <summary>The option values of an enumeration sensor. Public interface: never rename.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>
    /// Set on plain integer sensors (no unit or class). It makes Home Assistant expect a number, so
    /// that a JSON <c>null</c> shows as <c>unknown</c> instead of the text "None".
    /// </summary>
    public int? SuggestedDisplayPrecision { get; init; }

    /// <summary>The value can be set through <c>P/charger/set/&lt;key&gt;</c>.</summary>
    public bool IsCommand { get; init; }

    /// <summary>
    /// The value changes every second by nature (uptime, a clock, a countdown). It is in the state
    /// JSON, but a change in it alone does not make the hub publish: it goes out with the next real
    /// change, and at least once per heartbeat. See <see cref="ChargerStateJson.BuildStable"/>.
    /// </summary>
    public bool Volatile { get; init; }

    public Func<Charger, object?>? StationValue { get; init; }
    public Func<Socket, object?>? SocketValue { get; init; }
}

/// <summary>A catalogue row bound to the station or to one socket: it has its final key.</summary>
internal sealed record MqttEntity(string Key, MqttEntityDefinition Definition, int? SocketId)
{
    /// <summary>
    /// Reads the value from a snapshot, already converted and rounded: a <c>long</c>, a
    /// <c>double</c>, a <c>bool</c>, a <c>string</c>, or <c>null</c> when the hub does not know it
    /// (including every value of a socket whose read failed).
    /// </summary>
    public object? Read(Charger charger)
    {
        if (SocketId is not { } socketId)
        {
            return Definition.StationValue!(charger);
        }

        var socket = charger.Sockets.FirstOrDefault(candidate => candidate.Id.Value == socketId);
        return socket is null ? null : Definition.SocketValue!(socket);
    }
}

/// <summary>
/// Every entity the hub offers over MQTT (section 6.1 of the epic), in one table. The state JSON
/// (<see cref="ChargerStateJson"/>) and the discovery payload are both built from it, so they cannot
/// drift apart: component key = state JSON key = the <c>&lt;key&gt;</c> in <c>set/&lt;key&gt;</c>.
/// <para>
/// PUBLIC INTERFACE: keys, units and option values are what people build automations on. Renaming
/// one is a breaking change and needs a major version. Adding a row is not.
/// </para>
/// <para>
/// EVERY value the hub reads from the charger has a row here (a test checks it): nothing is left
/// to KNX or the dashboard alone. Values that change every second by nature - uptime, the station
/// clock, the age of the meter's last value, the setpoint's remaining valid time - are marked
/// <see cref="MqttEntityDefinition.Volatile"/>, so they do not cause a message every second.
/// </para>
/// </summary>
internal static class MqttEntityCatalog
{
    /// <summary>The key suffix of the one command: the max-current setpoint of a socket.</summary>
    public const string SlaveMaxCurrent = "slave_max_current";

    public const string Mode3StateSuffix = "mode3_state";

    public const string MeterTypeSuffix = "meter_type";

    private const string Measurement = "measurement";
    private const string TotalIncreasing = "total_increasing";
    private const string Total = "total";

    public static IReadOnlyList<MqttEntityDefinition> Station { get; } =
    [
        new()
        {
            // The controller board, not ambient.
            KeySuffix = "temperature", Name = "Controller temperature",
            Unit = "°C", DeviceClass = "temperature", StateClass = Measurement,
            EnabledByDefault = true, Diagnostic = true,
            StationValue = charger => Whole(charger.Temperature?.Celsius)
        },
        new()
        {
            KeySuffix = "active_max_current", Name = "Station max current",
            Unit = "A", DeviceClass = "current", StateClass = Measurement,
            EnabledByDefault = true, Diagnostic = true,
            StationValue = charger => Rounded(charger.StationActiveMaxCurrent?.Amperes, 1)
        },

        // --- the rest of the station (registers 100-178 and 1104-1105), diagnostic ---
        new()
        {
            // Register 1104, as the charger reports it: whether a back office is connected. The
            // meaning of each number is not in the Alfen specification, so it is passed on unchanged.
            KeySuffix = "ocpp_state", Name = "OCPP state", Diagnostic = true, SuggestedDisplayPrecision = 0,
            StationValue = charger => (long)charger.OcppState
        },
        new()
        {
            KeySuffix = "socket_count", Name = "Number of sockets", Diagnostic = true, SuggestedDisplayPrecision = 0,
            StationValue = charger => (long)charger.TotalSockets
        },
        new()
        {
            KeySuffix = "modbus_table_version", Name = "Modbus table version",
            Diagnostic = true, SuggestedDisplayPrecision = 0,
            StationValue = charger => (long)charger.ModbusTableVersion
        },
        new()
        {
            KeySuffix = "uptime", Name = "Uptime",
            Unit = "s", DeviceClass = "duration", Diagnostic = true, Volatile = true,
            StationValue = charger => Whole(charger.Uptime.TotalSeconds)
        },
        new()
        {
            // The station's own clock, with its offset from UTC (ISO 8601). Null when the station
            // reported no valid date.
            KeySuffix = "time", Name = "Station clock",
            DeviceClass = "timestamp", Diagnostic = true, Volatile = true,
            StationValue = charger => charger.StationTime == default
                ? null
                : charger.StationTime.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)
        },
        new()
        {
            // Offset from UTC, as configured on the station.
            KeySuffix = "time_zone_offset", Name = "Time zone offset",
            Unit = "min", DeviceClass = "duration", Diagnostic = true,
            StationValue = charger => (long)charger.TimeZoneOffset.TotalMinutes
        },
        new()
        {
            KeySuffix = "name", Name = "Station name", Diagnostic = true,
            StationValue = charger => Text(charger.Name)
        },
        new()
        {
            KeySuffix = "manufacturer", Name = "Manufacturer", Diagnostic = true,
            StationValue = charger => Text(charger.Manufacturer)
        },
        new()
        {
            KeySuffix = "firmware_version", Name = "Firmware version", Diagnostic = true,
            StationValue = charger => Text(charger.FirmwareVersion)
        },
        new()
        {
            KeySuffix = "platform_type", Name = "Platform type", Diagnostic = true,
            StationValue = charger => Text(charger.PlatformType)
        },
        new()
        {
            KeySuffix = "serial_number", Name = "Serial number", Diagnostic = true,
            StationValue = charger => Text(charger.SerialNumber)
        }
    ];

    public static IReadOnlyList<MqttEntityDefinition> Socket { get; } =
    [
        // --- enabled by default: the sums are right for single-phase and three-phase stations alike ---
        new()
        {
            KeySuffix = "real_power_sum", Name = "Charging power",
            Unit = "W", DeviceClass = "power", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.RealPowerSum?.Watts)
        },
        new()
        {
            KeySuffix = "real_energy_delivered_sum", Name = "Energy delivered",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing, EnabledByDefault = true,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyDeliveredSum?.WattHours)
        },
        new()
        {
            KeySuffix = Mode3StateSuffix, Name = "Charging state",
            DeviceClass = "enum", Options = Mode3StateNames.Options, EnabledByDefault = true,
            SocketValue = socket => Mode3StateNames.ToOption(socket.Status.Mode3State)
        },
        new()
        {
            // The setpoint read back from the charger (registers 1210-1211), so never optimistic.
            KeySuffix = SlaveMaxCurrent, Name = "Max current", Platform = MqttPlatform.Number,
            Unit = "A", DeviceClass = "current", EnabledByDefault = true, IsCommand = true,
            SocketValue = socket => Rounded(socket.Status.SlaveMaxCurrent.Current?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "actual_applied_max_current", Name = "Applied max current",
            Unit = "A", DeviceClass = "current", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.Status.ActualAppliedMaxCurrent?.Amperes, 1)
        },

        // --- the other sums. Enabled by default where a user looks at them or automates on them
        //     (current, power factor, frequency); the rest is offered but disabled ---
        new()
        {
            KeySuffix = "current_sum", Name = "Current sum",
            Unit = "A", DeviceClass = "current", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.CurrentSum?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "power_factor_sum", Name = "Power factor",
            DeviceClass = "power_factor", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.PowerFactorSum?.Value, 2)
        },
        new()
        {
            KeySuffix = "frequency", Name = "Frequency",
            Unit = "Hz", DeviceClass = "frequency", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.Frequency?.Hertz, 1)
        },
        new()
        {
            // The Power value object holds VA here.
            KeySuffix = "apparent_power_sum", Name = "Apparent power",
            Unit = "VA", DeviceClass = "apparent_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentPowerSum?.Watts)
        },
        new()
        {
            // The Power value object holds var here.
            KeySuffix = "reactive_power_sum", Name = "Reactive power",
            Unit = "var", DeviceClass = "reactive_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactivePowerSum?.Watts)
        },
        new()
        {
            KeySuffix = "real_energy_consumed_sum", Name = "Energy consumed",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyConsumedSum?.WattHours)
        },
        new()
        {
            // The Energy value object holds varh here.
            KeySuffix = "reactive_energy_sum", Name = "Reactive energy",
            Unit = "varh", DeviceClass = "reactive_energy", StateClass = Total,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactiveEnergySum?.WattHours)
        },

        // Per phase: always offered and enabled, because the hub cannot tell from the registers how
        // the station is wired. A phase the meter does not report is null (shown as unknown).
        new()
        {
            KeySuffix = "voltage_l1", Name = "Voltage L1",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL1N?.Volts)
        },
        new()
        {
            KeySuffix = "voltage_l2", Name = "Voltage L2",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL2N?.Volts)
        },
        new()
        {
            KeySuffix = "voltage_l3", Name = "Voltage L3",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL3N?.Volts)
        },
        new()
        {
            KeySuffix = "current_l1", Name = "Current L1",
            Unit = "A", DeviceClass = "current", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.CurrentL1?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "current_l2", Name = "Current L2",
            Unit = "A", DeviceClass = "current", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.CurrentL2?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "current_l3", Name = "Current L3",
            Unit = "A", DeviceClass = "current", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.CurrentL3?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "real_power_l1", Name = "Power L1",
            Unit = "W", DeviceClass = "power", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.RealPowerL1?.Watts)
        },
        new()
        {
            KeySuffix = "real_power_l2", Name = "Power L2",
            Unit = "W", DeviceClass = "power", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.RealPowerL2?.Watts)
        },
        new()
        {
            KeySuffix = "real_power_l3", Name = "Power L3",
            Unit = "W", DeviceClass = "power", StateClass = Measurement, EnabledByDefault = true,
            SocketValue = socket => Whole(socket.EnergyMeasurements.RealPowerL3?.Watts)
        },
        new()
        {
            // 1 or 3.
            KeySuffix = "charge_phases", Name = "Charging phases", SuggestedDisplayPrecision = 0,
            EnabledByDefault = true,
            SocketValue = socket => (long)socket.Status.ChargePhases
        },

        // The rest of the meter (registers 306-425): everything the charger offers, for whoever
        // wants it; disabled by default. A value the meter does not report is null.
        new()
        {
            KeySuffix = "voltage_l1_l2", Name = "Voltage L1-L2",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL1L2?.Volts)
        },
        new()
        {
            KeySuffix = "voltage_l2_l3", Name = "Voltage L2-L3",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL2L3?.Volts)
        },
        new()
        {
            KeySuffix = "voltage_l3_l1", Name = "Voltage L3-L1",
            Unit = "V", DeviceClass = "voltage", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.VoltageL3L1?.Volts)
        },
        new()
        {
            KeySuffix = "current_n", Name = "Current N",
            Unit = "A", DeviceClass = "current", StateClass = Measurement,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.CurrentN?.Amperes, 1)
        },
        new()
        {
            KeySuffix = "power_factor_l1", Name = "Power factor L1",
            DeviceClass = "power_factor", StateClass = Measurement,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.PowerFactorL1?.Value, 2)
        },
        new()
        {
            KeySuffix = "power_factor_l2", Name = "Power factor L2",
            DeviceClass = "power_factor", StateClass = Measurement,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.PowerFactorL2?.Value, 2)
        },
        new()
        {
            KeySuffix = "power_factor_l3", Name = "Power factor L3",
            DeviceClass = "power_factor", StateClass = Measurement,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.PowerFactorL3?.Value, 2)
        },
        new()
        {
            KeySuffix = "apparent_power_l1", Name = "Apparent power L1",
            Unit = "VA", DeviceClass = "apparent_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentPowerL1?.Watts)
        },
        new()
        {
            KeySuffix = "apparent_power_l2", Name = "Apparent power L2",
            Unit = "VA", DeviceClass = "apparent_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentPowerL2?.Watts)
        },
        new()
        {
            KeySuffix = "apparent_power_l3", Name = "Apparent power L3",
            Unit = "VA", DeviceClass = "apparent_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentPowerL3?.Watts)
        },
        new()
        {
            KeySuffix = "reactive_power_l1", Name = "Reactive power L1",
            Unit = "var", DeviceClass = "reactive_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactivePowerL1?.Watts)
        },
        new()
        {
            KeySuffix = "reactive_power_l2", Name = "Reactive power L2",
            Unit = "var", DeviceClass = "reactive_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactivePowerL2?.Watts)
        },
        new()
        {
            KeySuffix = "reactive_power_l3", Name = "Reactive power L3",
            Unit = "var", DeviceClass = "reactive_power", StateClass = Measurement,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactivePowerL3?.Watts)
        },
        new()
        {
            KeySuffix = "real_energy_delivered_l1", Name = "Energy delivered L1",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyDeliveredL1?.WattHours)
        },
        new()
        {
            KeySuffix = "real_energy_delivered_l2", Name = "Energy delivered L2",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyDeliveredL2?.WattHours)
        },
        new()
        {
            KeySuffix = "real_energy_delivered_l3", Name = "Energy delivered L3",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyDeliveredL3?.WattHours)
        },
        new()
        {
            KeySuffix = "real_energy_consumed_l1", Name = "Energy consumed L1",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyConsumedL1?.WattHours)
        },
        new()
        {
            KeySuffix = "real_energy_consumed_l2", Name = "Energy consumed L2",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyConsumedL2?.WattHours)
        },
        new()
        {
            KeySuffix = "real_energy_consumed_l3", Name = "Energy consumed L3",
            Unit = "kWh", DeviceClass = "energy", StateClass = TotalIncreasing,
            SocketValue = socket => KiloWattHours(socket.EnergyMeasurements.RealEnergyConsumedL3?.WattHours)
        },
        new()
        {
            // The Energy value object holds VAh here. Home Assistant has no device class for it.
            KeySuffix = "apparent_energy_sum", Name = "Apparent energy",
            Unit = "VAh", StateClass = TotalIncreasing,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentEnergySum?.WattHours)
        },
        new()
        {
            KeySuffix = "apparent_energy_l1", Name = "Apparent energy L1",
            Unit = "VAh", StateClass = TotalIncreasing,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentEnergyL1?.WattHours)
        },
        new()
        {
            KeySuffix = "apparent_energy_l2", Name = "Apparent energy L2",
            Unit = "VAh", StateClass = TotalIncreasing,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentEnergyL2?.WattHours)
        },
        new()
        {
            KeySuffix = "apparent_energy_l3", Name = "Apparent energy L3",
            Unit = "VAh", StateClass = TotalIncreasing,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ApparentEnergyL3?.WattHours)
        },
        new()
        {
            KeySuffix = "reactive_energy_l1", Name = "Reactive energy L1",
            Unit = "varh", DeviceClass = "reactive_energy", StateClass = Total,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactiveEnergyL1?.WattHours)
        },
        new()
        {
            KeySuffix = "reactive_energy_l2", Name = "Reactive energy L2",
            Unit = "varh", DeviceClass = "reactive_energy", StateClass = Total,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactiveEnergyL2?.WattHours)
        },
        new()
        {
            KeySuffix = "reactive_energy_l3", Name = "Reactive energy L3",
            Unit = "varh", DeviceClass = "reactive_energy", StateClass = Total,
            SocketValue = socket => Whole(socket.EnergyMeasurements.ReactiveEnergyL3?.WattHours)
        },

        // --- diagnostic. Enabled by default: what tells whether the charger follows the setpoint
        //     (operative, safe current, setpoint valid / in use). The rest is disabled ---
        new()
        {
            // The hub's own enumeration value (1 to 9): the charger reports a string, not an integer.
            KeySuffix = Mode3StateSuffix + "_code", Name = "Charging state code",
            Diagnostic = true, SuggestedDisplayPrecision = 0,
            SocketValue = socket => socket.Status.Mode3State is { } state ? (long)(int)state : null
        },
        new()
        {
            // A bit mask: 1 initialised, 2 updated, 4 warning, 8 error.
            KeySuffix = "meter_state", Name = "Meter state", Diagnostic = true, SuggestedDisplayPrecision = 0,
            SocketValue = socket => (long)socket.EnergyMeasurements.MeterState
        },
        new()
        {
            // How the energy meter is connected (register 305).
            KeySuffix = MeterTypeSuffix, Name = "Meter type",
            DeviceClass = "enum", Options = MeterTypeNames.Options, Diagnostic = true,
            SocketValue = socket => MeterTypeNames.ToOption(socket.EnergyMeasurements.MeterType)
        },
        new()
        {
            // The charger's own number: 0 RTU, 1 TCP/IP, 2 UDP, 3 P1, 4 other.
            KeySuffix = MeterTypeSuffix + "_code", Name = "Meter type code",
            Diagnostic = true, SuggestedDisplayPrecision = 0,
            SocketValue = socket => Enum.IsDefined(socket.EnergyMeasurements.MeterType)
                ? (long)(int)socket.EnergyMeasurements.MeterType
                : null
        },
        new()
        {
            // Register 301-304: how long ago the meter last delivered a measurement.
            KeySuffix = "meter_last_value_age", Name = "Meter value age",
            Unit = "s", DeviceClass = "duration", StateClass = Measurement, Diagnostic = true, Volatile = true,
            SocketValue = socket => Rounded(socket.EnergyMeasurements.MeterLastValueTimestamp.TotalSeconds, 1)
        },
        new()
        {
            KeySuffix = "operative", Name = "Operative", Platform = MqttPlatform.BinarySensor,
            EnabledByDefault = true, Diagnostic = true,
            SocketValue = socket => socket.Status.Availability == 1
        },
        new()
        {
            KeySuffix = "safe_current", Name = "Safe current",
            Unit = "A", DeviceClass = "current", StateClass = Measurement,
            EnabledByDefault = true, Diagnostic = true,
            SocketValue = socket => Rounded(socket.Status.ActiveLoadBalancingSafeCurrent?.Amperes, 1)
        },
        new()
        {
            KeySuffix = SlaveMaxCurrent + "_valid", Name = "Max current setpoint valid",
            Platform = MqttPlatform.BinarySensor, EnabledByDefault = true, Diagnostic = true,
            SocketValue = socket => socket.Status.SlaveMaxCurrent.ValidFor > TimeSpan.Zero
        },
        new()
        {
            // Register 1208-1209. While the hub holds a setpoint it re-writes it every poll, so this
            // stays at the charger's validity time (about 60 s); it counts down only when the hub
            // writes nothing, and is 0 when the charger is on its safe current. Volatile: a 59/60
            // flicker or a countdown must not publish every second - the moment it reaches 0 is
            // published at once anyway, because "_valid" above changes in the same message.
            KeySuffix = SlaveMaxCurrent + "_valid_time", Name = "Max current setpoint valid time",
            Unit = "s", DeviceClass = "duration", StateClass = Measurement, Diagnostic = true, Volatile = true,
            SocketValue = socket => (long)socket.Status.SlaveMaxCurrent.ValidFor.TotalSeconds
        },
        new()
        {
            KeySuffix = SlaveMaxCurrent + "_accounted_for", Name = "Max current setpoint in use",
            Platform = MqttPlatform.BinarySensor, EnabledByDefault = true, Diagnostic = true,
            SocketValue = socket => socket.Status.ModbusSlaveReceivedSetPointAccountedFor == 1
        }
    ];

    /// <summary>The largest number of sockets an Alfen station has.</summary>
    public const int MaxSockets = 2;

    /// <summary>
    /// How many sockets the station says it has (register 1105): one, or two. Socket 1 is always
    /// there; socket 2 is offered only when the station reports it - also when its own read failed,
    /// in which case its values are <c>null</c>.
    /// </summary>
    public static int SocketCount(Charger charger) => charger.TotalSockets >= MaxSockets ? MaxSockets : 1;

    public static string StationKey(string suffix) => $"station_{suffix}";

    public static string SocketKey(int socketId, string suffix) => $"socket{socketId}_{suffix}";

    /// <summary>Every entity of a station with that many sockets, in the fixed order of the state JSON.</summary>
    public static IReadOnlyList<MqttEntity> For(int socketCount)
    {
        var entities = new List<MqttEntity>(Station.Count + (socketCount * Socket.Count));

        foreach (var definition in Station)
        {
            entities.Add(new MqttEntity(StationKey(definition.KeySuffix), definition, SocketId: null));
        }

        for (var socketId = 1; socketId <= socketCount; socketId++)
        {
            foreach (var definition in Socket)
            {
                entities.Add(new MqttEntity(SocketKey(socketId, definition.KeySuffix), definition, socketId));
            }
        }

        return entities;
    }

    // Values are rounded to what their unit deserves, so that measurement noise does not make every
    // state message different. Round AFTER widening to double, or 16.1f becomes 16.100000381469727.
    private static object? Whole(float? value)
        => value is { } known ? (long)Math.Round((double)known, MidpointRounding.AwayFromZero) : null;

    private static object? Whole(double? value)
        => value is { } known ? (long)Math.Round(known, MidpointRounding.AwayFromZero) : null;

    private static object? Rounded(float? value, int decimals)
        // "+ 0.0" turns a negative zero into a plain zero (it would be written as "-0").
        => value is { } known ? Math.Round((double)known, decimals, MidpointRounding.AwayFromZero) + 0.0 : null;

    /// <summary>A text the charger did not report (an empty register) is unknown, not an empty text.</summary>
    private static object? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static object? Rounded(double? value, int decimals)
        => value is { } known ? Math.Round(known, decimals, MidpointRounding.AwayFromZero) + 0.0 : null;

    private static object? KiloWattHours(double? wattHours)
        => wattHours is { } known ? Math.Round(known / 1000.0, 3, MidpointRounding.AwayFromZero) + 0.0 : null;
}

/// <summary>
/// The text values of the meter type (register 305). PUBLIC INTERFACE, like the charging state.
/// </summary>
internal static class MeterTypeNames
{
    /// <summary>In the order of <see cref="MeterType"/> (codes 0 to 4).</summary>
    public static IReadOnlyList<string> Options { get; } = ["rtu", "tcp_ip", "udp", "p1", "other"];

    public static string? ToOption(MeterType type) => type switch
    {
        MeterType.Rtu => "rtu",
        MeterType.TcpIp => "tcp_ip",
        MeterType.Udp => "udp",
        MeterType.P1 => "p1",
        MeterType.Other => "other",
        _ => null
    };
}

/// <summary>
/// The text values of the charging state. PUBLIC INTERFACE: the nine values become part of what
/// people build on with the first release. <c>unavailable</c> and <c>unknown</c> are avoided on
/// purpose - Home Assistant uses those words itself.
/// </summary>
internal static class Mode3StateNames
{
    /// <summary>In the order of <see cref="Mode3State"/> (codes 1 to 9).</summary>
    public static IReadOnlyList<string> Options { get; } =
    [
        "disconnected",
        "connected",
        "waiting_for_vehicle",
        "waiting_for_charger",
        "charging",
        "waiting_for_charger_ventilation",
        "charging_ventilation",
        "error",
        "fault"
    ];

    public static string? ToOption(Mode3State? state) => state switch
    {
        Mode3State.A => "disconnected",                    // no vehicle connected
        Mode3State.B1 => "connected",                      // vehicle connected, charger not offering power
        Mode3State.B2 => "waiting_for_vehicle",            // charger offers power, vehicle not drawing
        Mode3State.C1 => "waiting_for_charger",            // vehicle ready, charger not offering power
        Mode3State.C2 => "charging",
        Mode3State.D1 => "waiting_for_charger_ventilation", // as C1, ventilation required
        Mode3State.D2 => "charging_ventilation",            // charging, ventilation required
        Mode3State.E => "error",                           // error, no power from the charger
        Mode3State.F => "fault",                           // charger not available
        _ => null
    };
}
