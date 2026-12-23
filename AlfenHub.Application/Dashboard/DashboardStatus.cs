using AlfenHub.Application.Abstractions;
using AlfenHub.Application.Charging;
using System.Text.Json;

namespace AlfenHub.Application.Dashboard;

/// <summary>
/// What the hub is connected to at this moment: the charger (its source) and every output that is
/// switched on. The dashboard page asks for it on its own (<c>GET /api/status</c>), apart from the
/// readings, so it stays true while the charger gives no reading at all.
/// <para>
/// It holds names and yes/no answers only: no host name, no address, no credential.
/// </para>
/// </summary>
public sealed record DashboardStatus(SourceStatusDto Source, IReadOnlyList<OutputStatusDto> Outputs)
{
    /// <summary>What the page calls the connection to the charger.</summary>
    public const string SourceName = "Modbus";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The status as it is now. Outputs in registration order, only the ones that are switched on:
    /// an output that is switched off is not on the dashboard at all.
    /// </summary>
    public static DashboardStatus From(IChargerConnectionStatus source, IEnumerable<IChargerOutput> outputs) => new(
        new SourceStatusDto(SourceName, source.IsConnected),
        outputs
            .Where(output => output.IsSwitchedOn)
            .Select(OutputStatusDto.From)
            .ToList());

    /// <summary>The body of <c>GET /api/status</c>: camelCase, one line.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>The charger as the dashboard's status shows it: connected when the last poll was answered.</summary>
public sealed record SourceStatusDto(string Name, bool Connected);

/// <summary>
/// One switched-on output as the dashboard shows it. <see cref="Configured"/> is false when it is
/// switched on but lacks what it cannot run without (MQTT: a broker host); such an output is never
/// <see cref="Connected"/>.
/// </summary>
public sealed record OutputStatusDto(string Name, bool Configured, bool Connected)
{
    public static OutputStatusDto From(IChargerOutput output)
        => new(output.Name, output.IsEnabled, output.IsEnabled && output.IsConnected);
}
