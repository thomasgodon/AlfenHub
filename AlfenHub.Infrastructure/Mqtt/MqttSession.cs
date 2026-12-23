using AlfenHub.Application.Charging.Commands;
using AlfenHub.Application.Control;
using AlfenHub.Domain.ValueObjects;
using MediatR;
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
    private readonly HubInfo _hub;
    private readonly ISender _sender;
    private readonly IMaxCurrentLimit _maxCurrentLimit;
    private readonly ILogger<MqttSession> _logger;

    // What this connection has been told so far. Null: nothing yet.
    private DiscoveryInput? _publishedDiscovery;
    private DateTimeOffset? _rediscoverAt;
    private bool? _publishedSourceOnline;

    // The published state without its volatile values: what the publish policy compares.
    private string? _publishedStableJson;
    private DateTimeOffset? _statePublishedAt;

    // The state JSON of the snapshot it was built from, so a tick without a new snapshot costs nothing.
    private ChargerSnapshot? _jsonSnapshot;
    private string? _json;
    private string? _stableJson;

    public MqttSession(
        IMqttConnection connection,
        MqttOutput output,
        IOptions<MqttOptions> options,
        TimeProvider timeProvider,
        HubInfo hub,
        ISender sender,
        IMaxCurrentLimit maxCurrentLimit,
        ILogger<MqttSession> logger)
    {
        _connection = connection;
        _output = output;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _timeProvider = timeProvider;
        _hub = hub;
        _sender = sender;
        _maxCurrentLimit = maxCurrentLimit;
        _logger = logger;
    }

    /// <summary>
    /// How long to wait after Home Assistant's birth message before sending discovery again: a
    /// random 1 to 5 s, so that many devices do not all answer in the same instant.
    /// </summary>
    internal Func<TimeSpan> BirthDelay { get; set; } =
        () => TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001));

    /// <summary>
    /// Right after a connect: the hub is online, and listens for commands and for Home Assistant's
    /// birth message. The session is clean, so a command sent while the hub was away is not
    /// delivered now.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await PublishStatusAsync(MqttTopics.Online, cancellationToken);
        await _connection.SubscribeAsync(_topics.CommandFilter, MqttQos.AtLeastOnce, cancellationToken);

        if (_options.DiscoveryEnabled)
        {
            await _connection.SubscribeAsync(_topics.HomeAssistantStatus, MqttQos.AtLeastOnce, cancellationToken);
        }
    }

    /// <summary>
    /// Called on every wake-up of the background loop (a new snapshot, or a few times a second).
    /// Publishes what is due, in the contract's order: discovery (once the first reading is in,
    /// again after Home Assistant's birth message or when the device information changed), the
    /// source's availability when it changed, then the state when the publish policy says so.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var snapshot = _output.Latest;
        var sourceOnline = SourceAvailability.IsOnline(snapshot?.ReceivedAt, now);

        // Serial and model are known only after the first successful poll: discovery waits for it.
        if (_options.DiscoveryEnabled && snapshot is not null)
        {
            await PublishDiscoveryIfDueAsync(snapshot, now, cancellationToken);
        }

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

        // Compared without the volatile values (uptime, clock, a countdown): those go out with the
        // next real change and with every heartbeat, but never cause a message by themselves.
        var (json, stableJson) = StateJson(snapshot);
        if (StatePublishPolicy.ShouldPublish(
                sourceOnline, stableJson, _publishedStableJson, _statePublishedAt, now,
                _options.MinPublishInterval, _options.HeartbeatInterval))
        {
            await PublishStateAsync(json, stableJson, now, cancellationToken);
        }
    }

    /// <summary>Called for every message on a subscribed topic. Never throws for a bad message.</summary>
    public async Task HandleMessageAsync(MqttInboundMessage message, CancellationToken cancellationToken)
    {
        if (message.Topic == _topics.HomeAssistantStatus)
        {
            OnHomeAssistantStatus(message.Payload);
            return;
        }

        if (message.Topic.StartsWith(_topics.CommandPrefix, StringComparison.Ordinal))
        {
            try
            {
                await HandleCommandAsync(message, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // A command that cannot be applied must not take the connection down with it.
                _logger.LogError(e, "MQTT: the command on {Topic} failed: {Message}", message.Topic, e.Message);
            }

            return;
        }

        _logger.LogDebug("Ignoring MQTT message on {Topic}", message.Topic);
    }

    /// <summary>
    /// <c>P/charger/set/&lt;key&gt;</c>. The one command is the max current of a socket; it takes the
    /// same path as a KNX write: a <see cref="SetSocketMaxCurrentCommand"/> through MediatR into the
    /// control buffer, which the polling loop writes to the charger on every tick. Every valid
    /// command is forwarded, also a repeated one. Anything else is a warning and changes nothing.
    /// </summary>
    private async Task HandleCommandAsync(MqttInboundMessage message, CancellationToken cancellationToken)
    {
        var key = message.Topic[_topics.CommandPrefix.Length..];

        // A retained command would be applied again on every (re)connect, long after it was meant.
        if (message.Retained)
        {
            _logger.LogWarning(
                "MQTT: ignoring the retained message on {Topic}; commands must not be published with the retain flag",
                message.Topic);
            return;
        }

        var snapshot = _output.Latest;
        var socketCount = snapshot is null ? MqttEntityCatalog.MaxSockets : MqttEntityCatalog.SocketCount(snapshot.Charger);
        var socketId = MaxCurrentSocket(key, socketCount);
        if (socketId is null)
        {
            _logger.LogWarning("MQTT: ignoring the command on {Topic}: '{Key}' is not a command of this charger", message.Topic, ForLog(key));
            return;
        }

        // Rejected, not queued: nothing is applied later when the charger comes back.
        if (!SourceAvailability.IsOnline(snapshot?.ReceivedAt, _timeProvider.GetUtcNow()))
        {
            _logger.LogWarning("MQTT: rejecting the command on {Topic}: the charger is not reachable", message.Topic);
            return;
        }

        if (_maxCurrentLimit.Amperes is not { } limit)
        {
            _logger.LogWarning(
                "MQTT: rejecting the command on {Topic}: there is no max-current limit; set AlfenModbusOptions__MaxCurrent",
                message.Topic);
            return;
        }

        var result = MaxCurrentCommandParser.Parse(message.Payload, limit);
        if (result.Amperes is not { } amperes)
        {
            _logger.LogWarning(
                "MQTT: rejecting the command on {Topic} with payload '{Payload}': {Reason}",
                message.Topic,
                ForLog(message.Payload),
                result.Rejection);
            return;
        }

        await _sender.Send(
            new SetSocketMaxCurrentCommand(new SocketId(socketId.Value), new ElectricCurrent(amperes)),
            cancellationToken);

        _logger.LogInformation("MQTT: max current of socket {SocketId} set to {Amperes} A", socketId.Value, amperes);
    }

    /// <summary>The socket a command key addresses, or null when it is not a command of this station.</summary>
    private static int? MaxCurrentSocket(string key, int socketCount)
    {
        for (var socketId = 1; socketId <= socketCount; socketId++)
        {
            if (key == MqttEntityCatalog.SocketKey(socketId, MqttEntityCatalog.SlaveMaxCurrent))
            {
                return socketId;
            }
        }

        return null;
    }

    /// <summary>What somebody else sent, cut to a length that is safe to log.</summary>
    private static string ForLog(string value)
    {
        const int max = 40;
        var text = value.Length <= max ? value : value[..max] + "…";
        return string.Concat(text.Select(c => char.IsControl(c) ? '?' : c));
    }

    /// <summary>
    /// Home Assistant (re)started: it has forgotten every device that is not retained on the broker,
    /// and the hub's discovery is not retained on purpose (retained discovery brings deleted
    /// entities back). So send it again, after a short random delay.
    /// </summary>
    private void OnHomeAssistantStatus(string payload)
    {
        if (!_options.DiscoveryEnabled ||
            !string.Equals(payload.Trim(), MqttTopics.Online, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Several birth messages in a row do not push the moment further away.
        _rediscoverAt ??= _timeProvider.GetUtcNow() + BirthDelay();
        _logger.LogInformation("MQTT: Home Assistant is online; sending discovery again shortly");
    }

    private async Task PublishDiscoveryIfDueAsync(ChargerSnapshot snapshot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var charger = snapshot.Charger;
        var input = new DiscoveryInput(
            ChargerIdentity.From(charger),
            MqttEntityCatalog.SocketCount(charger),
            _maxCurrentLimit.Amperes);

        var birthDue = _rediscoverAt is { } at && now >= at;
        if (input == _publishedDiscovery && !birthDue)
        {
            return;
        }

        // QoS 1, not retained.
        await _connection.PublishAsync(
            _topics.Discovery,
            DiscoveryPayloadBuilder.Build(input, _topics, _hub),
            MqttQos.AtLeastOnce,
            retain: false,
            cancellationToken);

        _logger.LogInformation(
            "MQTT: sent Home Assistant discovery for device {DeviceId} ({Sockets} socket(s))",
            _topics.DeviceId,
            input.SocketCount);

        _publishedDiscovery = input;
        _rediscoverAt = null;

        // After every discovery message: status, availability and state again, so the new entities
        // have their values at once. Availability and state follow below, in the same tick.
        await PublishStatusAsync(MqttTopics.Online, cancellationToken);
        _publishedSourceOnline = null;
        _publishedStableJson = null;
        _statePublishedAt = null;
    }

    /// <summary>
    /// Before a clean disconnect: say <c>offline</c> ourselves, because the broker publishes the last
    /// will only when the connection is lost.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => PublishStatusAsync(MqttTopics.Offline, cancellationToken);

    private (string Json, string StableJson) StateJson(ChargerSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot, _jsonSnapshot) || _json is null || _stableJson is null)
        {
            _json = ChargerStateJson.Build(snapshot.Charger);
            _stableJson = ChargerStateJson.BuildStable(snapshot.Charger);
            _jsonSnapshot = snapshot;
        }

        return (_json, _stableJson);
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

    private async Task PublishStateAsync(string json, string stableJson, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _connection.PublishAsync(_topics.State, json, MqttQos.AtMostOnce, retain: true, cancellationToken);
        _publishedStableJson = stableJson;
        _statePublishedAt = now;
    }
}
