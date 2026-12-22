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
    private readonly MqttTopics _topics;
    private readonly ILogger<MqttSession> _logger;

    public MqttSession(
        IMqttConnection connection,
        IOptions<MqttOptions> options,
        ILogger<MqttSession> logger)
    {
        _connection = connection;
        _topics = new MqttTopics(options.Value);
        _logger = logger;
    }

    /// <summary>Right after a connect: the hub is online.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await PublishStatusAsync(MqttTopics.Online, cancellationToken);
    }

    /// <summary>Called on every wake-up of the background loop (a new snapshot, or at least once a second).</summary>
    public Task TickAsync(CancellationToken cancellationToken) => Task.CompletedTask;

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

    private Task PublishStatusAsync(string payload, CancellationToken cancellationToken)
        => _connection.PublishAsync(_topics.Status, payload, MqttQos.AtLeastOnce, retain: true, cancellationToken);
}
