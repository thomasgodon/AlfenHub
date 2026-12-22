using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Infrastructure.Alfen;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Infrastructure;

/// <summary>The register → domain mapping, fed with raw register blocks (no charger needed).</summary>
public class AlfenModbusGatewayMappingTests
{
    private const int EnergyStart = AlfenModbusConstants.SocketEnergyMeasurementsStartAddress;
    private const int StatusStart = AlfenModbusConstants.SocketStatusAndTransactionStartAddress;
    private const int StationStart = AlfenModbusConstants.StationStatusStartAddress;

    [Fact]
    public void MapSocket_WithNaNRegisters_GivesUnknownValuesNotZero()
    {
        var socket = ChargerFactory.UnknownSocket(new SocketId(1));

        var energy = socket.EnergyMeasurements;
        Assert.Null(energy.VoltageL1N);
        Assert.Null(energy.VoltageL3L1);
        Assert.Null(energy.CurrentSum);
        Assert.Null(energy.PowerFactorSum);
        Assert.Null(energy.Frequency);
        Assert.Null(energy.RealPowerSum);
        Assert.Null(energy.ApparentPowerSum);
        Assert.Null(energy.ReactivePowerSum);
        Assert.Null(energy.RealEnergyDeliveredSum);
        Assert.Null(energy.RealEnergyConsumedSum);
        Assert.Null(energy.ApparentEnergySum);
        Assert.Null(energy.ReactiveEnergySum);

        var status = socket.Status;
        Assert.Null(status.Mode3State);
        Assert.Null(status.ActualAppliedMaxCurrent);
        Assert.Null(status.SlaveMaxCurrent.Current);
        Assert.Null(status.ActiveLoadBalancingSafeCurrent);
    }

    [Fact]
    public void MapSocket_WithOnePhaseUnavailable_KeepsTheOthersKnown()
    {
        // A single-phase station: L1 is measured, L2 is NaN.
        var energy = new ushort[AlfenModbusConstants.SocketEnergyMeasurementsRegisterCount];
        Put(energy, 306 - EnergyStart, 230.5f.ToUshortArray());
        Put(energy, 308 - EnergyStart, [0xFFFF, 0xFFFF]);
        var status = new ushort[AlfenModbusConstants.SocketStatusAndTransactionRegisterCount];
        Put(status, 1210 - StatusStart, 16f.ToUshortArray());

        var socket = AlfenModbusGateway.MapSocket(energy, status, new SocketId(1));

        Assert.Equal(new Voltage(230.5f), socket.EnergyMeasurements.VoltageL1N);
        Assert.Null(socket.EnergyMeasurements.VoltageL2N);
        // All-zero registers are a real 0, not "unknown".
        Assert.Equal(new Voltage(0f), socket.EnergyMeasurements.VoltageL3N);
        Assert.Equal(new Energy(0d), socket.EnergyMeasurements.RealEnergyDeliveredSum);
        Assert.Equal(new ElectricCurrent(16f), socket.Status.SlaveMaxCurrent.Current);
    }

    [Fact]
    public void MapCharger_WithNaNStationRegisters_GivesUnknownStationValues()
    {
        var charger = AlfenModbusGateway.MapCharger(
            new ushort[AlfenModbusConstants.ProductIdentificationRegisterCount],
            ChargerFactory.NaNFill(AlfenModbusConstants.StationStatusRegisterCount),
            sockets: []);

        Assert.Null(charger.StationActiveMaxCurrent);
        Assert.Null(charger.Temperature);
    }

    [Fact]
    public void MapCharger_DecodesStationValues()
    {
        var station = new ushort[AlfenModbusConstants.StationStatusRegisterCount];
        Put(station, 1100 - StationStart, 32f.ToUshortArray());
        Put(station, 1102 - StationStart, 21.5f.ToUshortArray());
        station[1105 - StationStart] = 1;

        var charger = AlfenModbusGateway.MapCharger(
            new ushort[AlfenModbusConstants.ProductIdentificationRegisterCount], station, sockets: []);

        Assert.Equal(new ElectricCurrent(32f), charger.StationActiveMaxCurrent);
        Assert.Equal(new Temperature(21.5f), charger.Temperature);
        Assert.Equal((ushort)1, charger.TotalSockets);
    }

    private static void Put(ushort[] block, int offset, ushort[] words) => Array.Copy(words, 0, block, offset, words.Length);
}
