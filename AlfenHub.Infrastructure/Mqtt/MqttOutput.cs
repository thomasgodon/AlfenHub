using AlfenHub.Application.Abstractions;
using AlfenHub.Domain.Charging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// The MQTT output as the polling loop sees it. <see cref="PublishAsync"/> only stores the snapshot
/// and the time it arrived, then returns: one slot, newest wins, no growing queue. All network work
/// is done by <see cref="MqttPublisherService"/>, so a broker that is down, slow or unreachable
/// never delays the Modbus poll loop (and with it the setpoint refresh).
/// </summary>
internal sealed class MqttOutput : IChargerOutput
{
    private readonly MqttOptions _options;
    private readonly IMqttConnection _connection;
    private readonly TimeProvider _timeProvider;

    private ChargerSnapshot? _latest;

    public MqttOutput(IOptions<MqttOptions> options, IMqttConnection connection, TimeProvider timeProvider)
    {
        _options = options.Value;
        _connection = connection;
        _timeProvider = timeProvider;
    }

    public string Name => "MQTT";

    public bool IsSwitchedOn => _options.Enabled;

    /// <summary>
    /// MQTT is on by default, but without a broker host it does nothing: then it does not run and
    /// gets no readings. The dashboard still shows it, greyed, as "not configured" (instead of
    /// "connecting…" forever), because <see cref="IsSwitchedOn"/> is true.
    /// </summary>
    public bool IsEnabled => _options.IsActive;

    public bool IsConnected => _connection.IsConnected;

    /// <summary>Wakes the background service: a new snapshot, an inbound message or a lost connection.</summary>
    public WakeSignal Wake { get; } = new();

    /// <summary>The newest snapshot handed over by the polling loop, or null before the first successful poll.</summary>
    public ChargerSnapshot? Latest => Volatile.Read(ref _latest);

    public Task PublishAsync(Charger charger, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _latest, new ChargerSnapshot(charger, _timeProvider.GetUtcNow()));
        Wake.Set();
        return Task.CompletedTask;
    }
}

/// <summary>A charger snapshot and the moment the polling loop handed it over (the last successful poll).</summary>
internal sealed record ChargerSnapshot(Charger Charger, DateTimeOffset ReceivedAt);
