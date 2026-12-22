using System.Globalization;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>Either the amperes to apply, or why the payload was rejected.</summary>
internal readonly record struct MaxCurrentCommandResult(float? Amperes, string? Rejection)
{
    public bool IsAccepted => Amperes is not null;

    public static MaxCurrentCommandResult Accepted(float amperes) => new(amperes, null);

    public static MaxCurrentCommandResult Rejected(string reason) => new(null, reason);
}

/// <summary>
/// The payload of <c>P/charger/set/socket&lt;n&gt;_slave_max_current</c>, as a pure function: a decimal
/// number with a point (<c>16</c>, <c>16.5</c>), from 0 up to and including the limit. Zero to 6 A
/// is valid: it pauses charging.
/// </summary>
internal static class MaxCurrentCommandParser
{
    public static MaxCurrentCommandResult Parse(string? payload, double limit)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return MaxCurrentCommandResult.Rejected("the payload is empty");
        }

        // Invariant culture: a point, never a comma, whatever the machine's language is.
        if (!double.TryParse(
                payload,
                NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite |
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var amperes))
        {
            return MaxCurrentCommandResult.Rejected("the payload is not a number (expected for example 16 or 16.5)");
        }

        if (!double.IsFinite(amperes))
        {
            return MaxCurrentCommandResult.Rejected("the payload is not a finite number");
        }

        if (amperes < 0)
        {
            return MaxCurrentCommandResult.Rejected("the value is below 0 A");
        }

        if (amperes > limit)
        {
            return MaxCurrentCommandResult.Rejected(
                string.Create(CultureInfo.InvariantCulture, $"the value is above the limit of {limit} A"));
        }

        // "+ 0f" turns a negative zero into zero.
        return MaxCurrentCommandResult.Accepted((float)amperes + 0f);
    }
}
