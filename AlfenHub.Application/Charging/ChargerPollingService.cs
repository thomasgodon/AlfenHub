using AlfenHub.Application.Control;
using AlfenHub.Application.Events;
using AlfenHub.Application.Health;
using AlfenHub.Domain.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Application.Charging;

/// <summary>
/// The polling loop (the orchestration that used to live inside <c>AlfenModbusClient</c>). Each
/// cycle it re-asserts any pending setpoints to the charger, reads a fresh snapshot, and dispatches
/// the resulting domain events. All device I/O goes through <see cref="IChargerGateway"/>; this
/// service has no knowledge of Modbus or KNX.
/// </summary>
public sealed class ChargerPollingService
{
    /// <summary>The polling loop's name in the hub's health.</summary>
    public const string LoopName = "charger polling";

    private readonly IChargerGateway _gateway;
    private readonly IChargerControlBuffer _controlBuffer;
    private readonly IMaxCurrentLimit _maxCurrentLimit;
    private readonly ISetpointTakeover _setpointTakeover;
    private readonly IDomainEventDispatcher _domainEventDispatcher;
    private readonly IChargerConnectionStatus _connectionStatus;
    private readonly HubHeartbeat _heartbeat;
    private readonly ChargerPollingOptions _options;
    private readonly ILogger<ChargerPollingService> _logger;

    public ChargerPollingService(
        IChargerGateway gateway,
        IChargerControlBuffer controlBuffer,
        IMaxCurrentLimit maxCurrentLimit,
        ISetpointTakeover setpointTakeover,
        IDomainEventDispatcher domainEventDispatcher,
        IChargerConnectionStatus connectionStatus,
        HubHeartbeat heartbeat,
        IOptions<ChargerPollingOptions> options,
        ILogger<ChargerPollingService> logger)
    {
        _gateway = gateway;
        _controlBuffer = controlBuffer;
        _maxCurrentLimit = maxCurrentLimit;
        _setpointTakeover = setpointTakeover;
        _domainEventDispatcher = domainEventDispatcher;
        _connectionStatus = connectionStatus;
        _options = options.Value;
        _logger = logger;

        _heartbeat = heartbeat;
        _heartbeat.Watch(LoopName, _options.PollInterval);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Every cycle, answered or not: a charger that is offline is not a hub that hangs.
                _heartbeat.Beat(LoopName);

                await Task.Delay(_options.PollInterval, cancellationToken);

                // Whether this cycle got a reading: what the dashboard shows as "Modbus connected".
                var answered = false;

                try
                {
                    // Re-assert pending setpoints first (mirrors the previous write-before-read order).
                    foreach (var setpoint in _controlBuffer.GetPending())
                    {
                        await _gateway.WriteMaxCurrentAsync(setpoint.SocketId, setpoint.MaxCurrent, cancellationToken);
                    }

                    var charger = await _gateway.GetAsync(cancellationToken);

                    answered = true;
                    _connectionStatus.Report(answered: true);

                    // Before the reading goes to the outputs, so they see the limit with the first one.
                    _maxCurrentLimit.Observe(charger);

                    // After a restart: take over the setpoint the charger still holds (first reading
                    // only), so the next cycle re-asserts it before its valid time runs out.
                    _setpointTakeover.Observe(charger);

                    await _domainEventDispatcher.DispatchAsync(charger.ReleaseEvents(), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    // A failure after the reading (a handler that throws) says nothing about the charger.
                    if (!answered)
                    {
                        _connectionStatus.Report(answered: false);
                    }

                    _logger.LogError(e, "{Message}", e.Message);
                }
            }
        }, cancellationToken);
    }
}
