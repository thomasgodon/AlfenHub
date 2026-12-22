using AlfenHub.Domain.Charging;

namespace AlfenHub.Application.Control;

/// <summary>
/// Carries the max-current setpoint across a restart of the hub. The hub keeps setpoints in memory
/// only, so after a restart it would write nothing until an output sends a value again - and the
/// charger falls back to its safe current once the setpoint's valid time has run out (a paused car
/// starts charging). The charger itself still holds the last setpoint for that valid time, so the
/// hub takes it over from its <b>first reading after start</b> and keeps re-writing it.
/// <para>
/// Only that one reading counts, and a setpoint an output has set in the meantime always wins. A
/// hub that was down for longer than the valid time finds nothing to take over.
/// </para>
/// </summary>
public interface ISetpointTakeover
{
    /// <summary>Called by the polling loop with every reading; only the first one is used.</summary>
    void Observe(Charger charger);
}
