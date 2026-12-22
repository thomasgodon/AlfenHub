using AlfenHub.Infrastructure.Mqtt;

namespace AlfenHub.Tests.TestData;

internal sealed record PublishedMessage(string Topic, string Payload, MqttQos Qos, bool Retain);

/// <summary>
/// A hand-written <see cref="IMqttConnection"/>: no broker, no network. Records what the hub does
/// and lets a test fail connects, drop the connection and deliver inbound messages.
/// </summary>
internal sealed class FakeMqttConnection : IMqttConnection
{
    private readonly object _lock = new();
    private readonly List<MqttConnectSettings> _connects = [];
    private readonly List<PublishedMessage> _published = [];
    private readonly List<(string Filter, MqttQos Qos)> _subscriptions = [];
    private volatile bool _connected;
    private int _connectFailures;
    private int _disconnects;

    public bool IsConnected => _connected;

    public Func<MqttInboundMessage, Task>? MessageReceived { get; set; }

    public Action? ConnectionLost { get; set; }

    /// <summary>How many of the next connects throw (the broker is unreachable).</summary>
    public int ConnectFailures
    {
        get => Volatile.Read(ref _connectFailures);
        set => Volatile.Write(ref _connectFailures, value);
    }

    public int Disconnects => Volatile.Read(ref _disconnects);

    public IReadOnlyList<MqttConnectSettings> Connects
    {
        get { lock (_lock) { return _connects.ToArray(); } }
    }

    public IReadOnlyList<PublishedMessage> Published
    {
        get { lock (_lock) { return _published.ToArray(); } }
    }

    public IReadOnlyList<(string Filter, MqttQos Qos)> Subscriptions
    {
        get { lock (_lock) { return _subscriptions.ToArray(); } }
    }

    public IReadOnlyList<string> PublishedTopics => Published.Select(message => message.Topic).ToArray();

    public IReadOnlyList<PublishedMessage> PublishedTo(string topic)
        => Published.Where(message => message.Topic == topic).ToArray();

    public void ClearPublished()
    {
        lock (_lock) { _published.Clear(); }
    }

    public Task ConnectAsync(MqttConnectSettings settings, CancellationToken cancellationToken)
    {
        lock (_lock) { _connects.Add(settings); }

        if (ConnectFailures > 0)
        {
            Interlocked.Decrement(ref _connectFailures);
            return Task.FromException(new IOException("The broker is unreachable."));
        }

        _connected = true;
        return Task.CompletedTask;
    }

    public Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken)
    {
        if (!_connected)
        {
            return Task.FromException(new IOException("Not connected."));
        }

        lock (_lock) { _published.Add(new PublishedMessage(topic, payload, qos, retain)); }
        return Task.CompletedTask;
    }

    public Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken)
    {
        if (!_connected)
        {
            return Task.FromException(new IOException("Not connected."));
        }

        lock (_lock) { _subscriptions.Add((topicFilter, qos)); }
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken)
    {
        _connected = false;
        Interlocked.Increment(ref _disconnects);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The broker went away: the connection is gone and the hub is told so.</summary>
    public void SimulateConnectionLoss()
    {
        _connected = false;
        ConnectionLost?.Invoke();
    }

    /// <summary>A message arrives on a subscribed topic.</summary>
    public Task DeliverAsync(string topic, string payload, bool retained = false)
        => MessageReceived?.Invoke(new MqttInboundMessage(topic, payload, retained)) ?? Task.CompletedTask;
}
