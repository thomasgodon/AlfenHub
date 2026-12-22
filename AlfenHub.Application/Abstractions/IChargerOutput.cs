using AlfenHub.Domain.Charging;

namespace AlfenHub.Application.Abstractions;

/// <summary>
/// Outbound port for one output of the hub (KNX, MQTT, ...). The application hands every fresh
/// charger snapshot to each enabled output; the adapter is responsible for encoding and transporting
/// the values, and for turning inbound traffic into application commands.
/// <para>
/// Several outputs run side by side. Every output is optional and off by default, and one failing
/// output must never stop another: the caller catches per output.
/// </para>
/// </summary>
public interface IChargerOutput
{
    /// <summary>Short display name of the output, for example <c>KNX</c>. Shown on the dashboard and in logs.</summary>
    string Name { get; }

    /// <summary>Whether the output is switched on in the configuration.</summary>
    bool IsEnabled { get; }

    /// <summary>Whether the output currently holds a working connection to its transport.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Hands over the latest charger snapshot. Called from the polling loop, so an implementation
    /// must not hold it up longer than it has to.
    /// </summary>
    Task PublishAsync(Charger charger, CancellationToken cancellationToken);
}
