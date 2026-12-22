using AlfenHub.Application.Control;
using MediatR;
using Microsoft.Extensions.Logging;

namespace AlfenHub.Application.Charging.Commands;

/// <summary>
/// Stores the requested setpoint in the control buffer. The polling loop re-asserts it to the
/// charger on its next cycle.
/// <para>
/// The last line of defence for every output: a setpoint below zero or above the max-current limit
/// is not stored. While the limit is still unknown (before the first reading, with no option set)
/// a setpoint is accepted as it always was.
/// </para>
/// </summary>
internal sealed class SetSocketMaxCurrentCommandHandler : IRequestHandler<SetSocketMaxCurrentCommand>
{
    private readonly IChargerControlBuffer _controlBuffer;
    private readonly IMaxCurrentLimit _maxCurrentLimit;
    private readonly ILogger<SetSocketMaxCurrentCommandHandler> _logger;

    public SetSocketMaxCurrentCommandHandler(
        IChargerControlBuffer controlBuffer,
        IMaxCurrentLimit maxCurrentLimit,
        ILogger<SetSocketMaxCurrentCommandHandler> logger)
    {
        _controlBuffer = controlBuffer;
        _maxCurrentLimit = maxCurrentLimit;
        _logger = logger;
    }

    public Task Handle(SetSocketMaxCurrentCommand request, CancellationToken cancellationToken)
    {
        if (request.MaxCurrent.Amperes < 0)
        {
            _logger.LogWarning(
                "Ignoring negative max-current setpoint {Amperes} A for socket {SocketId}",
                request.MaxCurrent.Amperes,
                request.SocketId);
            return Task.CompletedTask;
        }

        // Compared as float, the precision of the setpoint itself: 16.1 A is not above a 16.1 A limit.
        if (_maxCurrentLimit.Amperes is { } limit && request.MaxCurrent.Amperes > (float)limit)
        {
            _logger.LogWarning(
                "Ignoring max-current setpoint {Amperes} A for socket {SocketId}: above the limit of {Limit} A",
                request.MaxCurrent.Amperes,
                request.SocketId,
                limit);
            return Task.CompletedTask;
        }

        _controlBuffer.SetMaxCurrent(request.SocketId, request.MaxCurrent);
        return Task.CompletedTask;
    }
}
