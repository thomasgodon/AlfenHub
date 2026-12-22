using AlfenHub.Domain.Charging;
using Microsoft.Extensions.Logging;

namespace AlfenHub.Application.Control;

internal sealed class SetpointTakeover : ISetpointTakeover
{
    private readonly IChargerControlBuffer _controlBuffer;
    private readonly IMaxCurrentLimit _maxCurrentLimit;
    private readonly ILogger<SetpointTakeover> _logger;

    private int _done;

    public SetpointTakeover(
        IChargerControlBuffer controlBuffer, IMaxCurrentLimit maxCurrentLimit, ILogger<SetpointTakeover> logger)
    {
        _controlBuffer = controlBuffer;
        _maxCurrentLimit = maxCurrentLimit;
        _logger = logger;
    }

    public void Observe(Charger charger)
    {
        // Only the first reading after start: later, an expired or changed setpoint at the charger is
        // somebody's decision, not something to take over.
        if (Interlocked.Exchange(ref _done, 1) == 1)
        {
            return;
        }

        foreach (var socket in charger.Sockets)
        {
            var setpoint = socket.Status.SlaveMaxCurrent;

            if (setpoint.Current is not { } current || setpoint.ValidFor <= TimeSpan.Zero)
            {
                _logger.LogInformation(
                    "Socket {SocketId}: the charger holds no valid max-current setpoint to take over; " +
                    "it uses its safe current until an output sets one",
                    socket.Id.Value);
                continue;
            }

            // The same bounds as for a setpoint from an output (SetSocketMaxCurrentCommandHandler).
            if (current.Amperes < 0 ||
                (_maxCurrentLimit.Amperes is { } limit && current.Amperes > (float)limit))
            {
                _logger.LogWarning(
                    "Socket {SocketId}: not taking over the charger's max-current setpoint of {Amperes} A: " +
                    "it is outside 0 A to the max-current limit",
                    socket.Id.Value,
                    current.Amperes);
                continue;
            }

            if (_controlBuffer.TryAdoptMaxCurrent(socket.Id, current))
            {
                _logger.LogInformation(
                    "Socket {SocketId}: took over the max-current setpoint of {Amperes} A that the charger " +
                    "still held (valid for another {Seconds} s); the hub keeps it until an output sets another",
                    socket.Id.Value,
                    current.Amperes,
                    (long)setpoint.ValidFor.TotalSeconds);
            }
        }
    }
}
