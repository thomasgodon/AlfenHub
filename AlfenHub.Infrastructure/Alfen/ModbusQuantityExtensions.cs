using AlfenHub.Domain.ValueObjects;

namespace AlfenHub.Infrastructure.Alfen;

/// <summary>
/// Decodes a register section straight into a domain value object. A register the charger reports
/// as unavailable (NaN) becomes <c>null</c>: unknown stays unknown all the way into the domain.
/// The wire format itself lives in <see cref="ModbusRegisterExtensions"/>.
/// </summary>
internal static class ModbusQuantityExtensions
{
    public static Voltage? ToVoltage(this ushort[] data)
        => data.ToFloat() is { } value ? new Voltage(value) : null;

    public static ElectricCurrent? ToElectricCurrent(this ushort[] data)
        => data.ToFloat() is { } value ? new ElectricCurrent(value) : null;

    public static PowerFactor? ToPowerFactor(this ushort[] data)
        => data.ToFloat() is { } value ? new PowerFactor(value) : null;

    public static Frequency? ToFrequency(this ushort[] data)
        => data.ToFloat() is { } value ? new Frequency(value) : null;

    public static Power? ToPower(this ushort[] data)
        => data.ToFloat() is { } value ? new Power(value) : null;

    public static Temperature? ToTemperature(this ushort[] data)
        => data.ToFloat() is { } value ? new Temperature(value) : null;

    public static Energy? ToEnergy(this ushort[] data)
        => data.ToDouble() is { } value ? new Energy(value) : null;
}
