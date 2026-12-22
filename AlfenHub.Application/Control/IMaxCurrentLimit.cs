using AlfenHub.Domain.Charging;

namespace AlfenHub.Application.Control;

/// <summary>
/// The upper limit of the max-current setpoint: one value for every output, so the range a user is
/// offered (the number's <c>max</c> in Home Assistant) and the bound the hub enforces cannot
/// disagree.
/// </summary>
public interface IMaxCurrentLimit
{
    /// <summary>The limit in A, or null while the hub has no usable one.</summary>
    double? Amperes { get; }

    /// <summary>
    /// Called by the polling loop with every reading, before the reading goes to the outputs. The
    /// station's maximum current is taken from the first reading that carries one and kept until
    /// the hub restarts.
    /// </summary>
    void Observe(Charger charger);
}
