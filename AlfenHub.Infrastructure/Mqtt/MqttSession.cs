using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// What the hub does on one broker connection, from connect to disconnect. A new session is created
/// after every (re)connect, so everything "already sent" starts from scratch: status, discovery,
/// availability, state.
/// <para>
/// The session has no loop, no timer and no thread of its own: <see cref="MqttPublisherService"/>
/// calls it, one call at a time. That keeps the contract's behaviour testable with a fake
/// connection and a fake clock.
/// </para>
/// </summary>
internal sealed class MqttSession
{
    private readonly IMqttConnection _connection;
    private readonly MqttOutput _output;
    private readonly MqttOptions _options;
    private readonly MqttTopics _topics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttSession> _logger;

    // What this connection has been told so far. Null: nothing yet.
    private bool? _publishedSourceOnline;
    private string? _publishedStateJson;
    private DateTimeOffset? _statePublishedAt;

    // The state JSON of the snapshot it was built from, so a tick without a new snapshot costs nothing.
    private ChargerSnapshot? _jsonSnapshot;
    private string? _json;

    public MqttSession(
        IMqttConnection connection,
        MqttOutput output,
        IOptions<MqttOptions> options,
        TimeProvider timeProvider,
        ILogger<MqttSession> logger)
    {
        _connection = connection;
        _output = output;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Right after a connect: the hub is online.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await PublishStatusAsync(MqttTopics.Online, cancellationToken);
    }

    /// <summary>
    /// Called on every wake-up of the background loop (a new snapshot, or a few times a second).
    /// Publishes what is due: the source's availability when it changed, then the state when the
    /// publish policy says so.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var snapshot = _output.Latest;
        var sourceOnline = SourceAvailability.IsOnline(snapshot?.ReceivedAt, now);

        // Also on the first tick of a connection, before the first successful poll: "offline" then
        // replaces a stale retained "online" from the previous run.
        if (_publishedSourceOnline != sourceOnline)
        {
            await PublishAvailabilityAsync(sourceOnline, cancellationToken);
        }

        // Nothing is published to the state topic while the source is offline.
        if (snapshot is null || !sourceOnline)
        {
            return;
        }

        var json = StateJson(snapshot);
        if (StatePublishPolicy.ShouldPublish(
                sourceOnline, json, _publishedStateJson, _statePublishedAt, now,
                _options.MinPublishInterval, _options.HeartbeatInterval))
        {
            await PublishStateAsync(json, now, cancellationToken);
        }
    }

    /// <summary>Called for every message on a subscribed topic.</summary>
    public Task HandleMessageAsync(MqttInboundMessage message, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Ignoring MQTT message on {Topic}", message.Topic);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Before a clean disconnect: say <c>offline</c> ourselves, because the broker publishes the last
    /// will only when the connection is lost.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => PublishStatusAsync(MqttTopics.Offline, cancellationToken);

    private string StateJson(ChargerSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot, _jsonSnapshot) || _json is null)
        {
            _json = ChargerStateJson.Build(snapshot.Charger);
            _jsonSnapshot = snapshot;
        }

        return _json;
    }

    private Task PublishStatusAsync(string payload, CancellationToken cancellationToken)
        => _connection.PublishAsync(_topics.Status, payload, MqttQos.AtLeastOnce, retain: true, cancellationToken);

    private async Task PublishAvailabilityAsync(bool sourceOnline, CancellationToken cancellationToken)
    {
        await _connection.PublishAsync(
            _topics.Availability,
            sourceOnline ? MqttTopics.Online : MqttTopics.Offline,
            MqttQos.AtLeastOnce,
            retain: true,
            cancellationToken);

        if (sourceOnline)
        {
            _logger.LogInformation("MQTT: the charger delivers data; availability is online");
        }
        else if (_publishedSourceOnline is true)
        {
            _logger.LogWarning(
                "MQTT: no data from the charger for {Seconds} s; availability is offline",
                SourceAvailability.Timeout.TotalSeconds);
        }

        _publishedSourceOnline = sourceOnline;
    }

    private async Task PublishStateAsync(string json, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _connection.PublishAsync(_topics.State, json, MqttQos.AtMostOnce, retain: true, cancellationToken);
        _publishedStateJson = json;
        _statePublishedAt = now;
    }
}
