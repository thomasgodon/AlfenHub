namespace AlfenHub.Application.Control;

/// <summary>
/// What bounds a setpoint, whichever output it comes from. Bound from the <c>AlfenModbusOptions</c>
/// configuration section (key <c>MaxCurrent</c>, so <c>AlfenModbusOptions__MaxCurrent</c> as an
/// environment variable), next to the connection options and the poll interval.
/// </summary>
public sealed class ChargerControlOptions
{
    /// <summary>
    /// The upper limit, in A, for the max-current setpoint. Not set: the station's own maximum
    /// current (register 1100-1101). Only needed to go below that, for a supply that is smaller
    /// than the station's configuration.
    /// </summary>
    public double? MaxCurrent { get; init; }
}
