using System.Diagnostics;
using AlfenHub.Application.Control;
using AlfenHub.Infrastructure.Mqtt;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AlfenHub.Tests.TestData;

/// <summary>
/// Wires the MQTT output the way the host does, but with a fake connection, a fake clock and a log
/// sink: no broker, no network, no sleeping.
/// </summary>
internal sealed class MqttHarness
{
    public static readonly DateTimeOffset Start = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    /// <param name="configure">Changes to the MQTT options.</param>
    /// <param name="maxCurrent">The option <c>AlfenModbusOptions:MaxCurrent</c>; null: not set.</param>
    public MqttHarness(Action<MqttOptions>? configure = null, double? maxCurrent = null)
    {
        // Only the host: MQTT is on by default.
        Options = new MqttOptions { Host = "broker.example.lan" };
        configure?.Invoke(Options);
        Limit = new MaxCurrentLimit(
            Microsoft.Extensions.Options.Options.Create(new ChargerControlOptions { MaxCurrent = maxCurrent }),
            new ListLogger<MaxCurrentLimit>(Log));

        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Topics = new MqttTopics(Options);
        Time = new FakeTimeProvider(Start);
        Output = new MqttOutput(options, Connection, Time);
        Service = new MqttPublisherService(
            options, Connection, Output, CreateSession, Time, new ListLogger<MqttPublisherService>(Log));
        OptionsWrapper = options;
    }

    public MqttOptions Options { get; }
    public IOptions<MqttOptions> OptionsWrapper { get; }
    public MqttTopics Topics { get; }
    public FakeMqttConnection Connection { get; } = new();
    public FakeTimeProvider Time { get; }
    public LogSink Log { get; } = new();
    public MqttOutput Output { get; }
    public MqttPublisherService Service { get; }

    /// <summary>A session as the service creates one after every connect.</summary>
    public MqttSession CreateSession()
        => new(Connection, Output, OptionsWrapper, Time, Hub, Sender, Limit, new ListLogger<MqttSession>(Log))
        {
            // No randomness in tests.
            BirthDelay = () => BirthDelay
        };

    public HubInfo Hub { get; } = new("AlfenHub", "2.0.0", "https://github.com/thomasgodon/AlfenHub");

    /// <summary>The delay between Home Assistant's birth message and the repeated discovery.</summary>
    public TimeSpan BirthDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// A session on an established connection, driven by the test itself (no background service):
    /// connect, start, and forget what was published so far.
    /// </summary>
    public async Task<MqttSession> StartSessionAsync()
    {
        await Connection.ConnectAsync(MqttConnectSettings.From(Options, Topics), CancellationToken.None);
        var session = CreateSession();
        await session.StartAsync(CancellationToken.None);
        return session;
    }

    /// <summary>Records the commands the session sends through MediatR.</summary>
    public FakeSender Sender { get; } = new();

    /// <summary>The real limit resolver, fed by <see cref="PollAsync"/> as the polling loop feeds it.</summary>
    public IMaxCurrentLimit Limit { get; }

    /// <summary>
    /// A successful poll, as the polling loop does it: the limit sees the reading first, then the
    /// output is handed the snapshot.
    /// </summary>
    public Task PollAsync(AlfenHub.Domain.Charging.Charger? charger = null)
    {
        charger ??= ChargerFactory.CreateSingleSocket();
        Limit.Observe(charger);
        return Output.PublishAsync(charger, CancellationToken.None);
    }

    /// <summary>A message from the broker, handled by the session as the service does it.</summary>
    public static Task DeliverAsync(MqttSession session, string topic, string payload, bool retained = false)
        => session.HandleMessageAsync(new MqttInboundMessage(topic, payload, retained), CancellationToken.None);

    /// <summary>
    /// Lets the background service run until the condition holds, moving the fake clock forward in
    /// small steps so its timers fire. Fails after a few seconds of real time.
    /// </summary>
    public async Task RunUntilAsync(Func<bool> condition, string because)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException($"Not reached: {because}");
            }

            Time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1);
        }
    }
}
