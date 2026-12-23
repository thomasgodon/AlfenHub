using System.Reflection;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Infrastructure.Mqtt;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>
/// Everything the hub reads from the charger is offered over MQTT: every property of the domain
/// model must show up in the state JSON. The test changes one property at a time and expects the
/// JSON to change with it, so a field that is added to the domain (a new Modbus register) and
/// forgotten in <see cref="MqttEntityCatalog"/> fails here, by name.
/// </summary>
public class MqttEntityCatalogCompletenessTests
{
    /// <summary>
    /// Properties that are deliberately not a value of their own in the state JSON. Keep it short,
    /// and say why.
    /// </summary>
    private static readonly string[] LeftOut =
    [
        // The sockets themselves: their values are the socket<n>_ keys.
        $"{nameof(Charger)}.{nameof(Charger.Sockets)}"
    ];

    private static readonly Charger Baseline = ChargerFactory.CreateSingleSocket();
    private static readonly string BaselineJson = ChargerStateJson.Build(Baseline);

    public static TheoryData<string> StationProperties => Names(typeof(Charger));
    public static TheoryData<string> MeterProperties => Names(typeof(EnergyMeasurements));
    public static TheoryData<string> StatusProperties => Names(typeof(ChargingStatus));

    private static TheoryData<string> Names(Type type)
    {
        var data = new TheoryData<string>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (!LeftOut.Contains($"{type.Name}.{property.Name}"))
            {
                data.Add(property.Name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StationProperties))]
    public void EveryStationValue_IsInTheStateJson(string propertyName)
    {
        var property = typeof(Charger).GetProperty(propertyName)!;
        var factory = typeof(Charger).GetMethod(nameof(Charger.FromSnapshot))!;

        // The same charger, built again with that one value changed.
        var arguments = factory.GetParameters()
            .Select(parameter =>
            {
                if (parameter.Name == "sockets")
                {
                    return (object?)Baseline.Sockets;
                }

                var source = typeof(Charger).GetProperties().Single(candidate =>
                    string.Equals(candidate.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
                var value = source.GetValue(Baseline);
                return source.Name == propertyName ? Different(source, value) : value;
            })
            .ToArray();
        var changed = (Charger)factory.Invoke(null, arguments)!;

        Assert.NotEqual(property.GetValue(Baseline), property.GetValue(changed));
        AssertStateChanged(changed, $"Charger.{propertyName}");
    }

    [Theory]
    [MemberData(nameof(MeterProperties))]
    public void EveryMeterValue_IsInTheStateJson(string propertyName)
    {
        var socket = Baseline.Sockets.Single();
        var energy = With(socket.EnergyMeasurements, propertyName);

        AssertStateChanged(WithSocket(new Socket(socket.Id, energy, socket.Status)), $"EnergyMeasurements.{propertyName}");
    }

    [Theory]
    [MemberData(nameof(StatusProperties))]
    public void EveryStatusValue_IsInTheStateJson(string propertyName)
    {
        var socket = Baseline.Sockets.Single();
        var status = With(socket.Status, propertyName);

        AssertStateChanged(WithSocket(new Socket(socket.Id, socket.EnergyMeasurements, status)), $"ChargingStatus.{propertyName}");
    }

    [Fact]
    public void BothPartsOfTheSetpoint_AreInTheStateJson()
    {
        // ChargingStatus.SlaveMaxCurrent is two values in one: the current and its valid time.
        Assert.Equal(
            [nameof(MaxCurrentSetpoint.Current), nameof(MaxCurrentSetpoint.ValidFor)],
            typeof(MaxCurrentSetpoint)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(property => property.Name));

        var socket = Baseline.Sockets.Single();
        var setpoint = socket.Status.SlaveMaxCurrent;

        var otherCurrent = socket.Status with { SlaveMaxCurrent = setpoint with { Current = null } };
        var otherValidTime = socket.Status with { SlaveMaxCurrent = setpoint with { ValidFor = setpoint.ValidFor + TimeSpan.FromSeconds(5) } };

        AssertStateChanged(WithSocket(new Socket(socket.Id, socket.EnergyMeasurements, otherCurrent)), "MaxCurrentSetpoint.Current");
        AssertStateChanged(WithSocket(new Socket(socket.Id, socket.EnergyMeasurements, otherValidTime)), "MaxCurrentSetpoint.ValidFor");
    }

    [Fact]
    public void TheBaseline_KnowsEveryValue()
    {
        // Otherwise "set it to unknown" below would change nothing, and prove nothing.
        var socket = Baseline.Sockets.Single();
        object[] parts = [Baseline, socket.EnergyMeasurements, socket.Status];

        foreach (var part in parts)
        {
            foreach (var property in part.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Assert.True(property.GetValue(part) is not null, $"{part.GetType().Name}.{property.Name} is null in the test charger");
            }
        }

        Assert.NotNull(socket.Status.SlaveMaxCurrent.Current);
    }

    private static void AssertStateChanged(Charger changed, string what)
        => Assert.True(
            ChargerStateJson.Build(changed) != BaselineJson,
            $"{what} is read from the charger but is not in the MQTT state JSON. " +
            $"Add a row to {nameof(MqttEntityCatalog)} (and to the key table in the README).");

    private static Charger WithSocket(Socket socket)
        => Charger.FromSnapshot(
            Baseline.StationActiveMaxCurrent,
            Baseline.Temperature,
            Baseline.OcppState,
            Baseline.TotalSockets,
            [socket],
            Baseline.Name,
            Baseline.Manufacturer,
            Baseline.ModbusTableVersion,
            Baseline.FirmwareVersion,
            Baseline.PlatformType,
            Baseline.SerialNumber,
            Baseline.StationTime,
            Baseline.Uptime,
            Baseline.TimeZoneOffset);

    /// <summary>A copy of a record with one property changed (what <c>with</c> does, by name).</summary>
    private static T With<T>(T record, string propertyName) where T : class
    {
        var copy = (T)typeof(T).GetMethod("<Clone>$")!.Invoke(record, null)!;
        var property = typeof(T).GetProperty(propertyName)!;
        var before = property.GetValue(record);

        property.SetValue(copy, Different(property, before));

        Assert.NotEqual(before, property.GetValue(copy));
        return copy;
    }

    /// <summary>Another value of the same type: unknown for a value that can be unknown.</summary>
    private static object? Different(PropertyInfo property, object? current)
    {
        var type = property.PropertyType;

        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return null;
        }

        return current switch
        {
            ushort number => (ushort)(number + 1),
            short number => (short)(number + 1),
            string text => text + "x",
            TimeSpan time => time + TimeSpan.FromHours(1),
            DateTimeOffset moment => moment.AddHours(1),
            MeterType meterType => meterType == MeterType.Rtu ? MeterType.TcpIp : MeterType.Rtu,
            MaxCurrentSetpoint setpoint => setpoint with { Current = new ElectricCurrent(setpoint.Current!.Value.Amperes + 1f) },
            _ => throw new NotSupportedException(
                $"{property.DeclaringType!.Name}.{property.Name} has type {type.Name}: teach this test how to change it.")
        };
    }
}
