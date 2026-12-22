namespace AlfenHub.Infrastructure.Alfen;

/// <summary>
/// Connection options for the Alfen Modbus TCP endpoint. Bound from the <c>AlfenModbusOptions</c>
/// configuration section. (The poll interval and the max-current limit are bound separately into
/// the application layer's <c>ChargerPollingOptions</c> and <c>ChargerControlOptions</c> from the
/// same section: keys <c>PollInterval</c> and <c>MaxCurrent</c>.)
/// </summary>
public sealed class AlfenModbusOptions
{
    public string Host { get; init; } = default!;
    public int Port { get; init; } = 502;
}
