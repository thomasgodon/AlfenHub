namespace AlfenHub.Application.Charging;

/// <summary>
/// Whether the hub is talking to the charger right now, as the dashboard shows it ("Modbus").
/// <para>
/// It is the outcome of the most recent poll, not the Modbus library's own connected flag: that
/// flag can stay <c>true</c> on a dead connection, and a connection that is open but answers
/// nothing is of no use either. False from start-up until the first reading.
/// </para>
/// </summary>
public interface IChargerConnectionStatus
{
    /// <summary>Whether the most recent poll was answered with a reading.</summary>
    bool IsConnected { get; }

    /// <summary>Called by the polling loop after every poll: answered with a reading, or not.</summary>
    void Report(bool answered);
}

/// <inheritdoc />
internal sealed class ChargerConnectionStatus : IChargerConnectionStatus
{
    // Written by the polling loop, read by the dashboard's requests.
    private volatile bool _isConnected;

    public bool IsConnected => _isConnected;

    public void Report(bool answered) => _isConnected = answered;
}
