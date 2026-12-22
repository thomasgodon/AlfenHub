using AlfenHub.Domain.Charging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfenHub.Application.Control;

/// <summary>
/// Resolves the max-current limit: the option <c>AlfenModbusOptions:MaxCurrent</c> when it is set,
/// otherwise the station's maximum current (register 1100-1101) from the first reading after
/// start-up that carries one, kept until the hub restarts. If neither gives a usable value there is
/// no limit: no max-current number is offered over MQTT, and one warning names the option.
/// </summary>
internal sealed class MaxCurrentLimit : IMaxCurrentLimit
{
    private readonly ILogger<MaxCurrentLimit> _logger;
    private readonly object _lock = new();

    private double? _amperes;
    private bool _warned;

    public MaxCurrentLimit(IOptions<ChargerControlOptions> options, ILogger<MaxCurrentLimit> logger)
    {
        _logger = logger;

        var configured = options.Value.MaxCurrent;
        if (IsUsable(configured))
        {
            _amperes = configured;
            _logger.LogInformation(
                "Max-current limit: {Amperes} A (AlfenModbusOptions:MaxCurrent)", configured);
        }
        else if (configured is not null)
        {
            _logger.LogWarning(
                "AlfenModbusOptions:MaxCurrent is {Value}, which is not a usable limit; using the station's maximum current instead",
                configured);
        }
    }

    public double? Amperes
    {
        get { lock (_lock) { return _amperes; } }
    }

    public void Observe(Charger charger)
    {
        lock (_lock)
        {
            if (_amperes is not null)
            {
                return;
            }

            // Rounded to the step of the setpoint: 32 stays 32, and float noise does not end up in the range.
            double? station = charger.StationActiveMaxCurrent is { } current
                ? Math.Round((double)current.Amperes, 1, MidpointRounding.AwayFromZero)
                : null;

            if (IsUsable(station))
            {
                _amperes = station;
                _logger.LogInformation(
                    "Max-current limit: {Amperes} A (the station's maximum current)", station);
                return;
            }

            if (!_warned)
            {
                _warned = true;
                _logger.LogWarning(
                    "No usable max-current limit: the station does not report its maximum current and AlfenModbusOptions__MaxCurrent is not set. " +
                    "The max-current number is not offered over MQTT and MQTT commands are rejected; set AlfenModbusOptions__MaxCurrent to enable it");
            }
        }
    }

    private static bool IsUsable(double? amperes)
        => amperes is { } value && double.IsFinite(value) && value > 0;
}
