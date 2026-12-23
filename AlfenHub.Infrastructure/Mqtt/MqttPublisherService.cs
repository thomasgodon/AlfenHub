using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// Owns the broker connection: connects (with the last will), runs one <see cref="MqttSession"/> per
/// connection, reconnects with back-off (1 s to 30 s) and says <c>offline</c> on shutdown.
/// <para>
/// It runs entirely apart from the Modbus poll loop. The loop only hands snapshots to
/// <see cref="MqttOutput"/>; this service picks the newest one up when it is woken.
/// </para>
/// <para>
/// Disabled: does nothing at all. Enabled (the default) without a host: one warning in the log,
/// then nothing. With a CA file that cannot be read: one error, then nothing. The rest of the hub
/// runs in every case.
/// </para>
/// </summary>
internal sealed class MqttPublisherService : BackgroundService
{
    /// <summary>
    /// The loop wakes at least this often, so time-based work (the minimum publish interval, the
    /// heartbeat, the source timeout) is never late by more. A wake-up without a new snapshot is cheap.
    /// </summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly MqttOptions _options;
    private readonly IMqttConnection _connection;
    private readonly MqttOutput _output;
    private readonly Func<MqttSession> _sessionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttPublisherService> _logger;

    // Inbound messages arrive on the MQTT client's thread; they are handled on the service's own
    // loop, one at a time, in between ticks. Bounded and drop-oldest: never a growing queue.
    private readonly Channel<MqttInboundMessage> _inbox = Channel.CreateBounded<MqttInboundMessage>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public MqttPublisherService(
        IOptions<MqttOptions> options,
        IMqttConnection connection,
        MqttOutput output,
        Func<MqttSession> sessionFactory,
        TimeProvider timeProvider,
        ILogger<MqttPublisherService> logger)
    {
        _options = options.Value;
        _connection = connection;
        _output = output;
        _sessionFactory = sessionFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Never hold up host start-up: everything below runs off the caller's thread.
        await Task.Yield();

        if (!_options.Enabled || !IsConfigurationUsable())
        {
            return;
        }

        if (MqttSecurityCheck.GetWarning(_options) is { } securityWarning)
        {
            _logger.LogWarning("{Warning}", securityWarning);
        }

        if (_options is { UseTls: true, AllowUntrustedCertificates: true })
        {
            _logger.LogWarning(
                "MqttOptions__AllowUntrustedCertificates is on: the connection is encrypted, " +
                "but the broker's certificate is not checked, so it does not prove who the broker is.");
        }

        var settings = MqttConnectSettings.From(_options, new MqttTopics(_options));

        // Logged as text, so no logging provider can ever destructure the settings (and the password).
        var broker = settings.ToString();

        _connection.MessageReceived = OnMessageReceived;
        _connection.ConnectionLost = _output.Wake.Set;

        MqttSession? session = null;
        try
        {
            var failedAttempts = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _connection.ConnectAsync(settings, stoppingToken);
                    failedAttempts = 0;
                    _logger.LogInformation("Connected to the MQTT broker {Broker}", broker);

                    session = _sessionFactory();
                    await RunSessionAsync(session, stoppingToken);

                    _logger.LogWarning("Lost the connection to the MQTT broker {Broker}", broker);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    _logger.LogWarning("MQTT broker {Broker}: {Message}", broker, e.Message);
                    _logger.LogDebug(e, "MQTT failure details");

                    // A failure that left the connection up (not a transport fault) must not block
                    // the next connect: start again from a clean slate.
                    await DropConnectionAsync();
                }

                failedAttempts++;
                var delay = MqttBackoff.Delay(failedAttempts);
                _logger.LogInformation("Reconnecting to the MQTT broker in {Seconds} s", delay.TotalSeconds);

                try
                {
                    await Task.Delay(delay, _timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            await ShutdownAsync(session);
        }
    }

    private bool IsConfigurationUsable()
    {
        // MQTT is on by default, so this is what a hub without any MQTT settings sees: not an error.
        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            _logger.LogWarning(
                "MQTT is on, but MqttOptions__Host is empty: the hub runs without MQTT. " +
                "Set MqttOptions__Host to your broker, or MqttOptions__Enabled=false if you do not use MQTT.");
            return false;
        }

        if (_options.UseTls && !string.IsNullOrWhiteSpace(_options.CaCertificatePath))
        {
            try
            {
                foreach (var certificate in MqttCertificates.LoadCa(_options.CaCertificatePath))
                {
                    certificate.Dispose();
                }
            }
            catch (Exception e)
            {
                _logger.LogError(
                    "The CA certificate in MqttOptions__CaCertificatePath ('{Path}') cannot be read: {Message} The hub runs without MQTT.",
                    _options.CaCertificatePath,
                    e.Message);
                return false;
            }
        }

        return true;
    }

    private async Task RunSessionAsync(MqttSession session, CancellationToken cancellationToken)
    {
        // Messages that were meant for the previous connection are not for this one.
        while (_inbox.Reader.TryRead(out _))
        {
        }

        await session.StartAsync(cancellationToken);

        while (_connection.IsConnected)
        {
            while (_inbox.Reader.TryRead(out var message))
            {
                await session.HandleMessageAsync(message, cancellationToken);
            }

            await session.TickAsync(cancellationToken);
            await _output.Wake.WaitAsync(TickInterval, _timeProvider, cancellationToken);
        }
    }

    private Task OnMessageReceived(MqttInboundMessage message)
    {
        _inbox.Writer.TryWrite(message);
        _output.Wake.Set();
        return Task.CompletedTask;
    }

    private async Task DropConnectionAsync()
    {
        if (!_connection.IsConnected)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(ShutdownTimeout);
            await _connection.DisconnectAsync(timeout.Token).WaitAsync(ShutdownTimeout);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Could not close the MQTT connection after a failure");
        }
    }

    /// <summary>Says <c>offline</c> and disconnects cleanly. Bounded by a timeout, and never throws.</summary>
    private async Task ShutdownAsync(MqttSession? session)
    {
        _connection.MessageReceived = null;
        _connection.ConnectionLost = null;

        if (!_connection.IsConnected)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(ShutdownTimeout);

            if (session is not null)
            {
                await session.StopAsync(timeout.Token).WaitAsync(ShutdownTimeout);
            }

            await _connection.DisconnectAsync(timeout.Token).WaitAsync(ShutdownTimeout);
            _logger.LogInformation("Disconnected from the MQTT broker");
        }
        catch (Exception e)
        {
            _logger.LogWarning("Could not cleanly close the MQTT connection: {Message}", e.Message);
        }
    }
}
