using AlfenHub.Domain.Charging;

namespace AlfenHub.Infrastructure.Knx;

using Names = KnxCapabilities.SocketNames;
using StationNames = KnxCapabilities.StationNames;

/// <summary>
/// Encodes a charger snapshot into capability/byte pairs for KNX. Values are produced as wire-order
/// (big-endian) DPT payloads via <see cref="KnxDpt"/>; the building bus sends them verbatim. Kept as
/// a separate pure function so the encoding can be unit-tested without a live KNX connection.
/// <para>
/// Analog quantities are DPT 14 (4-byte float); energies are DPT 13 (4-byte signed) in their base
/// units (Wh / VAh / VARh); counts/enums are 1-byte (DPT 5); durations are DPT 13 seconds; the
/// station clock is DPT 19.
/// Identity strings are intentionally not exposed to KNX (dashboard only).
/// </para>
/// <para>
/// A value the charger did not report (<c>null</c> in the domain) produces no reading at all, so no
/// telegram is sent for it and the bus buffer keeps the last known value.
/// </para>
/// </summary>
internal static class KnxReadingEncoder
{
    public static IEnumerable<(string Capability, byte[] Value)> Encode(Charger charger)
    {
        foreach (var (capability, value) in EncodeAll(charger))
        {
            if (value is not null)
            {
                yield return (capability, value);
            }
        }
    }

    private static byte[]? Float(float? value) => value is { } known ? KnxDpt.Float(known) : null;

    private static IEnumerable<(string Capability, byte[]? Value)> EncodeAll(Charger charger)
    {
        yield return (KnxCapabilities.ForStation(StationNames.ModbusTableVersion), KnxDpt.UInt16(charger.ModbusTableVersion));
        yield return (KnxCapabilities.ForStation(StationNames.ActiveMaxCurrent), Float(charger.StationActiveMaxCurrent?.Amperes));
        yield return (KnxCapabilities.ForStation(StationNames.Temperature), Float(charger.Temperature?.Celsius));
        yield return (KnxCapabilities.ForStation(StationNames.OcppState), KnxDpt.UInt16(charger.OcppState));
        yield return (KnxCapabilities.ForStation(StationNames.NrOfSockets), KnxDpt.Byte(charger.TotalSockets));
        yield return (KnxCapabilities.ForStation(StationNames.Uptime), KnxDpt.Int32((long)charger.Uptime.TotalSeconds));
        yield return (KnxCapabilities.ForStation(StationNames.TimeZone), KnxDpt.Int16((int)charger.TimeZoneOffset.TotalMinutes));
        if (charger.StationTime != default)
        {
            yield return (KnxCapabilities.ForStation(StationNames.StationTime), KnxDpt.DateTime(charger.StationTime));
        }

        foreach (var socket in charger.Sockets)
        {
            foreach (var reading in EncodeSocket(socket))
            {
                yield return reading;
            }
        }
    }

    private static IEnumerable<(string Capability, byte[]? Value)> EncodeSocket(Socket socket)
    {
        var id = socket.Id.Value;
        var energy = socket.EnergyMeasurements;
        var status = socket.Status;

        (string, byte[]?) For(string name, byte[]? value) => (KnxCapabilities.ForSocket(id, name), value);

        // Energy values are sent as DPT 13 (4-byte signed) in their KNX base units: Wh / VAh / VARh.
        static byte[]? Wh(double? wattHours) => wattHours is { } known ? KnxDpt.Int32((long)known) : null;

        yield return For(Names.MeterState, KnxDpt.Byte(energy.MeterState));
        yield return For(Names.MeterType, KnxDpt.Byte((int)energy.MeterType));
        yield return For(Names.MeterLastValueTimestamp, KnxDpt.Int32((long)energy.MeterLastValueTimestamp.TotalSeconds));

        yield return For(Names.VoltageL1N, Float(energy.VoltageL1N?.Volts));
        yield return For(Names.VoltageL2N, Float(energy.VoltageL2N?.Volts));
        yield return For(Names.VoltageL3N, Float(energy.VoltageL3N?.Volts));
        yield return For(Names.VoltageL1L2, Float(energy.VoltageL1L2?.Volts));
        yield return For(Names.VoltageL2L3, Float(energy.VoltageL2L3?.Volts));
        yield return For(Names.VoltageL3L1, Float(energy.VoltageL3L1?.Volts));

        yield return For(Names.CurrentN, Float(energy.CurrentN?.Amperes));
        yield return For(Names.CurrentL1, Float(energy.CurrentL1?.Amperes));
        yield return For(Names.CurrentL2, Float(energy.CurrentL2?.Amperes));
        yield return For(Names.CurrentL3, Float(energy.CurrentL3?.Amperes));
        yield return For(Names.CurrentSum, Float(energy.CurrentSum?.Amperes));

        yield return For(Names.PowerFactorL1, Float(energy.PowerFactorL1?.Value));
        yield return For(Names.PowerFactorL2, Float(energy.PowerFactorL2?.Value));
        yield return For(Names.PowerFactorL3, Float(energy.PowerFactorL3?.Value));
        yield return For(Names.PowerFactorSum, Float(energy.PowerFactorSum?.Value));

        yield return For(Names.Frequency, Float(energy.Frequency?.Hertz));

        yield return For(Names.RealPowerL1, Float(energy.RealPowerL1?.Watts));
        yield return For(Names.RealPowerL2, Float(energy.RealPowerL2?.Watts));
        yield return For(Names.RealPowerL3, Float(energy.RealPowerL3?.Watts));
        yield return For(Names.RealPowerSum, Float(energy.RealPowerSum?.Watts));

        yield return For(Names.ApparentPowerL1, Float(energy.ApparentPowerL1?.Watts));
        yield return For(Names.ApparentPowerL2, Float(energy.ApparentPowerL2?.Watts));
        yield return For(Names.ApparentPowerL3, Float(energy.ApparentPowerL3?.Watts));
        yield return For(Names.ApparentPowerSum, Float(energy.ApparentPowerSum?.Watts));

        yield return For(Names.ReactivePowerL1, Float(energy.ReactivePowerL1?.Watts));
        yield return For(Names.ReactivePowerL2, Float(energy.ReactivePowerL2?.Watts));
        yield return For(Names.ReactivePowerL3, Float(energy.ReactivePowerL3?.Watts));
        yield return For(Names.ReactivePowerSum, Float(energy.ReactivePowerSum?.Watts));

        yield return For(Names.RealEnergyDeliveredL1, Wh(energy.RealEnergyDeliveredL1?.WattHours));
        yield return For(Names.RealEnergyDeliveredL2, Wh(energy.RealEnergyDeliveredL2?.WattHours));
        yield return For(Names.RealEnergyDeliveredL3, Wh(energy.RealEnergyDeliveredL3?.WattHours));
        yield return For(Names.RealEnergyDeliveredSum, Wh(energy.RealEnergyDeliveredSum?.WattHours));

        yield return For(Names.RealEnergyConsumedL1, Wh(energy.RealEnergyConsumedL1?.WattHours));
        yield return For(Names.RealEnergyConsumedL2, Wh(energy.RealEnergyConsumedL2?.WattHours));
        yield return For(Names.RealEnergyConsumedL3, Wh(energy.RealEnergyConsumedL3?.WattHours));
        yield return For(Names.RealEnergyConsumedSum, Wh(energy.RealEnergyConsumedSum?.WattHours));

        yield return For(Names.ApparentEnergyL1, Wh(energy.ApparentEnergyL1?.WattHours));
        yield return For(Names.ApparentEnergyL2, Wh(energy.ApparentEnergyL2?.WattHours));
        yield return For(Names.ApparentEnergyL3, Wh(energy.ApparentEnergyL3?.WattHours));
        yield return For(Names.ApparentEnergySum, Wh(energy.ApparentEnergySum?.WattHours));

        yield return For(Names.ReactiveEnergyL1, Wh(energy.ReactiveEnergyL1?.WattHours));
        yield return For(Names.ReactiveEnergyL2, Wh(energy.ReactiveEnergyL2?.WattHours));
        yield return For(Names.ReactiveEnergyL3, Wh(energy.ReactiveEnergyL3?.WattHours));
        yield return For(Names.ReactiveEnergySum, Wh(energy.ReactiveEnergySum?.WattHours));

        yield return For(Names.Availability, KnxDpt.Byte(status.Availability));
        yield return For(Names.Mode3State, status.Mode3State is { } mode3State ? KnxDpt.Byte((int)mode3State) : null);
        yield return For(Names.ActualAppliedMaxCurrent, Float(status.ActualAppliedMaxCurrent?.Amperes));
        yield return For(Names.SlaveMaxCurrent, Float(status.SlaveMaxCurrent.Current?.Amperes));
        yield return For(Names.SlaveMaxCurrentValidTime, KnxDpt.Int32((long)status.SlaveMaxCurrent.ValidFor.TotalSeconds));
        yield return For(Names.ActiveLoadBalancingSafeCurrent, Float(status.ActiveLoadBalancingSafeCurrent?.Amperes));
        yield return For(Names.ModbusSlaveReceivedSetpointAccountedFor, KnxDpt.Bool(status.ModbusSlaveReceivedSetPointAccountedFor != 0));
        yield return For(Names.ChargePhases, KnxDpt.Byte(status.ChargePhases));
    }
}
