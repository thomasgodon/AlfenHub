using System.Net;
using AlfenHub.Domain.Abstractions;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using FluentModbus;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Infrastructure.Alfen;

/// <summary>
/// Modbus TCP adapter for the Alfen charger. Implements the domain's <see cref="IChargerGateway"/>
/// port: reads the holding-register blocks (product identification, station status and per-socket
/// measurement/status) and maps them into the <see cref="Charger"/> aggregate, and writes the
/// max-current setpoint. Owns the TCP connection and (re)connects lazily.
/// <para>
/// Socket 2 is read only when the station status reports two sockets; the read is guarded so a
/// single-socket station that rejects slave address 2 falls back to one socket.
/// </para>
/// </summary>
internal sealed class AlfenModbusGateway : IChargerGateway, IDisposable
{
    private ModbusTcpClient _modbusClient = CreateClient();
    private readonly AlfenModbusOptions _options;
    private readonly ILogger<AlfenModbusGateway> _logger;
    private IPEndPoint? _endPoint;

    public AlfenModbusGateway(IOptions<AlfenModbusOptions> options, ILogger<AlfenModbusGateway> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    private static ModbusTcpClient CreateClient() => new() { ReadTimeout = 1000 };

    public async Task<Charger> GetAsync(CancellationToken cancellationToken)
    {
        await EnsureConnectedAsync(cancellationToken);

        var productIdentificationRegisters = await ReadRegistersAsync(
            AlfenModbusConstants.StationSlaveAddress,
            AlfenModbusConstants.ProductIdentificationStartAddress,
            AlfenModbusConstants.ProductIdentificationRegisterCount,
            cancellationToken);

        var stationStatusRegisters = await ReadRegistersAsync(
            AlfenModbusConstants.StationSlaveAddress,
            AlfenModbusConstants.StationStatusStartAddress,
            AlfenModbusConstants.StationStatusRegisterCount,
            cancellationToken);

        var sockets = new List<Socket>
        {
            await ReadSocketAsync(AlfenModbusConstants.Socket1SlaveAddress, new SocketId(1), cancellationToken)
        };

        var totalSockets = stationStatusRegisters
            .GetSection(1105, 1105, AlfenModbusConstants.StationStatusStartAddress, AlfenModbusConstants.StationStatusEndAddress)
            .ToUshort();

        if (totalSockets >= 2)
        {
            try
            {
                sockets.Add(await ReadSocketAsync(AlfenModbusConstants.Socket2SlaveAddress, new SocketId(2), cancellationToken));
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Could not read socket 2 even though the station reports {TotalSockets} sockets", totalSockets);
            }
        }

        return MapCharger(productIdentificationRegisters, stationStatusRegisters, sockets);
    }

    private async Task<Socket> ReadSocketAsync(int slaveAddress, SocketId socketId, CancellationToken cancellationToken)
    {
        var energyRegisters = await ReadRegistersAsync(
            slaveAddress,
            AlfenModbusConstants.SocketEnergyMeasurementsStartAddress,
            AlfenModbusConstants.SocketEnergyMeasurementsRegisterCount,
            cancellationToken);

        var statusRegisters = await ReadRegistersAsync(
            slaveAddress,
            AlfenModbusConstants.SocketStatusAndTransactionStartAddress,
            AlfenModbusConstants.SocketStatusAndTransactionRegisterCount,
            cancellationToken);

        return MapSocket(energyRegisters, statusRegisters, socketId);
    }

    /// <summary>
    /// Reads a contiguous holding-register range, splitting it into requests of at most 125 registers
    /// (the Modbus function-3 limit) and concatenating the result into a single block.
    /// </summary>
    private async Task<ushort[]> ReadRegistersAsync(int slaveAddress, int startAddress, int count, CancellationToken cancellationToken)
    {
        const int maxRegistersPerRequest = 125;

        var result = new ushort[count];
        var offset = 0;
        while (offset < count)
        {
            var chunk = Math.Min(maxRegistersPerRequest, count - offset);
            var data = (await InvokeAsync(() => _modbusClient.ReadHoldingRegistersAsync<ushort>(
                unitIdentifier: slaveAddress,
                startingAddress: startAddress + offset,
                count: chunk,
                cancellationToken))).ToArray();

            Array.Copy(data, 0, result, offset, chunk);
            offset += chunk;
        }

        return result;
    }

    public async Task WriteMaxCurrentAsync(SocketId socketId, ElectricCurrent maxCurrent, CancellationToken cancellationToken)
    {
        await EnsureConnectedAsync(cancellationToken);

        await InvokeAsync(() => _modbusClient.WriteMultipleRegistersAsync(
            unitIdentifier: socketId.Value,
            startingAddress: AlfenModbusConstants.ModbusSlaveMaxCurrentRegister,
            dataset: maxCurrent.Amperes.ToUshortArray(),
            cancellationToken));
    }

    /// <summary>
    /// Runs a Modbus I/O operation and, on a transport-level failure, tears the client down and
    /// replaces it with a fresh one so the next poll cycle reconnects from scratch. Merely calling
    /// <c>Disconnect()</c> is not enough: after a forced close FluentModbus's <c>IsConnected</c>
    /// (which reads the disposed socket's <c>Connected</c>) can report a stale <c>true</c>, so
    /// <see cref="EnsureConnectedAsync"/> would short-circuit and never reconnect — leaving every
    /// subsequent transaction hitting the disposed <c>NetworkStream</c> with
    /// <see cref="ObjectDisposedException"/>. A brand-new <see cref="ModbusTcpClient"/> reports
    /// <c>IsConnected == false</c> unambiguously, guaranteeing the reconnect. We also treat
    /// <see cref="ObjectDisposedException"/> and <see cref="InvalidOperationException"/> (FluentModbus's
    /// "TCP connection was closed unexpectedly") as transport faults. <see cref="ModbusException"/> is
    /// deliberately not caught — it is a valid protocol response on a healthy connection, so resetting
    /// on it would only churn. The exception is rethrown so the polling loop logs it.
    /// </summary>
    private async Task<T> InvokeAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception e) when (e is TimeoutException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException)
        {
            ResetClient();
            throw;
        }
    }

    private async Task InvokeAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception e) when (e is TimeoutException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException)
        {
            ResetClient();
            throw;
        }
    }

    private void ResetClient()
    {
        try
        {
            _modbusClient.Dispose();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Error while disposing the faulted Modbus client");
        }

        _modbusClient = CreateClient();
    }

    // internal (not private) so the register → domain mapping can be unit-tested without a charger.
    internal static Charger MapCharger(
        ushort[] productIdentificationRegisters,
        ushort[] stationStatusRegisters,
        IEnumerable<Socket> sockets)
    {
        const int idStart = AlfenModbusConstants.ProductIdentificationStartAddress;
        const int idEnd = AlfenModbusConstants.ProductIdentificationEndAddress;
        const int stationStart = AlfenModbusConstants.StationStatusStartAddress;
        const int stationEnd = AlfenModbusConstants.StationStatusEndAddress;

        var uptime = productIdentificationRegisters.GetSection(174, 177, idStart, idEnd).ToMilliseconds();
        var timeZoneOffset = TimeSpan.FromMinutes(productIdentificationRegisters.GetSection(178, 178, idStart, idEnd).ToShort());

        return Charger.FromSnapshot(
            stationActiveMaxCurrent: stationStatusRegisters.GetSection(1100, 1101, stationStart, stationEnd).ToElectricCurrent(),
            temperature: stationStatusRegisters.GetSection(1102, 1103, stationStart, stationEnd).ToTemperature(),
            ocppState: stationStatusRegisters.GetSection(1104, 1104, stationStart, stationEnd).ToUshort(),
            totalSockets: stationStatusRegisters.GetSection(1105, 1105, stationStart, stationEnd).ToUshort(),
            sockets: sockets,
            name: productIdentificationRegisters.GetSection(100, 116, idStart, idEnd).ToAsciiString(),
            manufacturer: productIdentificationRegisters.GetSection(117, 121, idStart, idEnd).ToAsciiString(),
            modbusTableVersion: productIdentificationRegisters.GetSection(122, 122, idStart, idEnd).ToShort(),
            firmwareVersion: productIdentificationRegisters.GetSection(123, 139, idStart, idEnd).ToAsciiString(),
            platformType: productIdentificationRegisters.GetSection(140, 156, idStart, idEnd).ToAsciiString(),
            serialNumber: productIdentificationRegisters.GetSection(157, 167, idStart, idEnd).ToAsciiString(),
            stationTime: ComposeStationTime(productIdentificationRegisters, timeZoneOffset),
            uptime: uptime,
            timeZoneOffset: timeZoneOffset);
    }

    private static DateTimeOffset ComposeStationTime(ushort[] productIdentificationRegisters, TimeSpan timeZoneOffset)
    {
        const int idStart = AlfenModbusConstants.ProductIdentificationStartAddress;
        const int idEnd = AlfenModbusConstants.ProductIdentificationEndAddress;

        try
        {
            var year = productIdentificationRegisters.GetSection(168, 168, idStart, idEnd).ToShort();
            var month = productIdentificationRegisters.GetSection(169, 169, idStart, idEnd).ToShort();
            var day = productIdentificationRegisters.GetSection(170, 170, idStart, idEnd).ToShort();
            var hour = productIdentificationRegisters.GetSection(171, 171, idStart, idEnd).ToShort();
            var minute = productIdentificationRegisters.GetSection(172, 172, idStart, idEnd).ToShort();
            var second = productIdentificationRegisters.GetSection(173, 173, idStart, idEnd).ToShort();

            return new DateTimeOffset(year, month, day, hour, minute, second, timeZoneOffset);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Registers were unavailable (NaN fill) or out of range — report no clock.
            return default;
        }
    }

    internal static Socket MapSocket(ushort[] energyRegisters, ushort[] statusRegisters, SocketId socketId)
    {
        const int energyStart = AlfenModbusConstants.SocketEnergyMeasurementsStartAddress;
        const int energyEnd = AlfenModbusConstants.SocketEnergyMeasurementsEndAddress;
        const int statusStart = AlfenModbusConstants.SocketStatusAndTransactionStartAddress;
        const int statusEnd = AlfenModbusConstants.SocketStatusAndTransactionEndAddress;

        var energyMeasurements = new EnergyMeasurements
        {
            MeterState = energyRegisters.GetSection(300, 300, energyStart, energyEnd).ToUshort(),
            MeterLastValueTimestamp = energyRegisters.GetSection(301, 304, energyStart, energyEnd).ToMilliseconds(),
            MeterType = ToMeterType(energyRegisters.GetSection(305, 305, energyStart, energyEnd).ToUshort()),

            VoltageL1N = energyRegisters.GetSection(306, 307, energyStart, energyEnd).ToVoltage(),
            VoltageL2N = energyRegisters.GetSection(308, 309, energyStart, energyEnd).ToVoltage(),
            VoltageL3N = energyRegisters.GetSection(310, 311, energyStart, energyEnd).ToVoltage(),
            VoltageL1L2 = energyRegisters.GetSection(312, 313, energyStart, energyEnd).ToVoltage(),
            VoltageL2L3 = energyRegisters.GetSection(314, 315, energyStart, energyEnd).ToVoltage(),
            VoltageL3L1 = energyRegisters.GetSection(316, 317, energyStart, energyEnd).ToVoltage(),

            CurrentN = energyRegisters.GetSection(318, 319, energyStart, energyEnd).ToElectricCurrent(),
            CurrentL1 = energyRegisters.GetSection(320, 321, energyStart, energyEnd).ToElectricCurrent(),
            CurrentL2 = energyRegisters.GetSection(322, 323, energyStart, energyEnd).ToElectricCurrent(),
            CurrentL3 = energyRegisters.GetSection(324, 325, energyStart, energyEnd).ToElectricCurrent(),
            CurrentSum = energyRegisters.GetSection(326, 327, energyStart, energyEnd).ToElectricCurrent(),

            PowerFactorL1 = energyRegisters.GetSection(328, 329, energyStart, energyEnd).ToPowerFactor(),
            PowerFactorL2 = energyRegisters.GetSection(330, 331, energyStart, energyEnd).ToPowerFactor(),
            PowerFactorL3 = energyRegisters.GetSection(332, 333, energyStart, energyEnd).ToPowerFactor(),
            PowerFactorSum = energyRegisters.GetSection(334, 335, energyStart, energyEnd).ToPowerFactor(),

            Frequency = energyRegisters.GetSection(336, 337, energyStart, energyEnd).ToFrequency(),

            RealPowerL1 = energyRegisters.GetSection(338, 339, energyStart, energyEnd).ToPower(),
            RealPowerL2 = energyRegisters.GetSection(340, 341, energyStart, energyEnd).ToPower(),
            RealPowerL3 = energyRegisters.GetSection(342, 343, energyStart, energyEnd).ToPower(),
            RealPowerSum = energyRegisters.GetSection(344, 345, energyStart, energyEnd).ToPower(),

            ApparentPowerL1 = energyRegisters.GetSection(346, 347, energyStart, energyEnd).ToPower(),
            ApparentPowerL2 = energyRegisters.GetSection(348, 349, energyStart, energyEnd).ToPower(),
            ApparentPowerL3 = energyRegisters.GetSection(350, 351, energyStart, energyEnd).ToPower(),
            ApparentPowerSum = energyRegisters.GetSection(352, 353, energyStart, energyEnd).ToPower(),

            ReactivePowerL1 = energyRegisters.GetSection(354, 355, energyStart, energyEnd).ToPower(),
            ReactivePowerL2 = energyRegisters.GetSection(356, 357, energyStart, energyEnd).ToPower(),
            ReactivePowerL3 = energyRegisters.GetSection(358, 359, energyStart, energyEnd).ToPower(),
            ReactivePowerSum = energyRegisters.GetSection(360, 361, energyStart, energyEnd).ToPower(),

            RealEnergyDeliveredL1 = energyRegisters.GetSection(362, 365, energyStart, energyEnd).ToEnergy(),
            RealEnergyDeliveredL2 = energyRegisters.GetSection(366, 369, energyStart, energyEnd).ToEnergy(),
            RealEnergyDeliveredL3 = energyRegisters.GetSection(370, 373, energyStart, energyEnd).ToEnergy(),
            RealEnergyDeliveredSum = energyRegisters.GetSection(374, 377, energyStart, energyEnd).ToEnergy(),

            RealEnergyConsumedL1 = energyRegisters.GetSection(378, 381, energyStart, energyEnd).ToEnergy(),
            RealEnergyConsumedL2 = energyRegisters.GetSection(382, 385, energyStart, energyEnd).ToEnergy(),
            RealEnergyConsumedL3 = energyRegisters.GetSection(386, 389, energyStart, energyEnd).ToEnergy(),
            RealEnergyConsumedSum = energyRegisters.GetSection(390, 393, energyStart, energyEnd).ToEnergy(),

            ApparentEnergyL1 = energyRegisters.GetSection(394, 397, energyStart, energyEnd).ToEnergy(),
            ApparentEnergyL2 = energyRegisters.GetSection(398, 401, energyStart, energyEnd).ToEnergy(),
            ApparentEnergyL3 = energyRegisters.GetSection(402, 405, energyStart, energyEnd).ToEnergy(),
            ApparentEnergySum = energyRegisters.GetSection(406, 409, energyStart, energyEnd).ToEnergy(),

            ReactiveEnergyL1 = energyRegisters.GetSection(410, 413, energyStart, energyEnd).ToEnergy(),
            ReactiveEnergyL2 = energyRegisters.GetSection(414, 417, energyStart, energyEnd).ToEnergy(),
            ReactiveEnergyL3 = energyRegisters.GetSection(418, 421, energyStart, energyEnd).ToEnergy(),
            ReactiveEnergySum = energyRegisters.GetSection(422, 425, energyStart, energyEnd).ToEnergy(),
        };

        var status = new ChargingStatus
        {
            Availability = statusRegisters.GetSection(1200, 1200, statusStart, statusEnd).ToUshort(),
            Mode3State = statusRegisters.GetSection(1201, 1205, statusStart, statusEnd).ToMode3State(),
            ActualAppliedMaxCurrent = statusRegisters.GetSection(1206, 1207, statusStart, statusEnd).ToElectricCurrent(),
            // 1208-1209 = remaining valid time (UNSIGNED32, s); 1210-1211 = the max-current setpoint (FLOAT32, A).
            SlaveMaxCurrent = new MaxCurrentSetpoint(
                statusRegisters.GetSection(1210, 1211, statusStart, statusEnd).ToElectricCurrent(),
                statusRegisters.GetSection(1208, 1209, statusStart, statusEnd).ToTimespan()),
            ActiveLoadBalancingSafeCurrent = statusRegisters.GetSection(1212, 1213, statusStart, statusEnd).ToElectricCurrent(),
            ModbusSlaveReceivedSetPointAccountedFor = statusRegisters.GetSection(1214, 1214, statusStart, statusEnd).ToUshort(),
            ChargePhases = statusRegisters.GetSection(1215, 1215, statusStart, statusEnd).ToUshort(),
        };

        return new Socket(socketId, energyMeasurements, status);
    }

    private static MeterType ToMeterType(ushort value) => value switch
    {
        0 => MeterType.Rtu,
        1 => MeterType.TcpIp,
        2 => MeterType.Udp,
        3 => MeterType.P1,
        _ => MeterType.Other
    };

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_modbusClient.IsConnected)
        {
            return;
        }

        _endPoint ??= await ResolveEndPointAsync(cancellationToken);

        try
        {
            _modbusClient.Connect(_endPoint, ModbusEndianness.BigEndian);

            if (_modbusClient.IsConnected)
            {
                _logger.LogInformation("Connected to {Host} at port: {Port}", _endPoint.Address, _endPoint.Port);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Something went wrong when trying to connect to {Host} at port: {Port}", _endPoint.Address, _endPoint.Port);
            throw;
        }
    }

    private async Task<IPEndPoint> ResolveEndPointAsync(CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(_options.Host, out var parsedIp))
        {
            return new IPEndPoint(parsedIp, _options.Port);
        }

        var hostEntry = await Dns.GetHostEntryAsync(_options.Host, cancellationToken);

        if (hostEntry.AddressList.Length == 0)
        {
            throw new ArgumentOutOfRangeException($"Could not resolve ip for host '{_options.Host}'");
        }

        parsedIp = hostEntry.AddressList[0].MapToIPv4();
        return new IPEndPoint(parsedIp, _options.Port);
    }

    public void Dispose() => _modbusClient.Dispose();
}
