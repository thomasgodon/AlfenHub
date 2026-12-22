using System.Text;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// The topics of the shared MQTT contract for this hub, derived from the options. With the default
/// prefix: <c>alfenhub/status</c>, <c>alfenhub/charger/availability</c>, <c>alfenhub/charger/state</c>,
/// <c>alfenhub/charger/set/&lt;key&gt;</c> and <c>homeassistant/device/alfenhub_charger/config</c>.
/// <para>
/// Topics, JSON keys and unique ids are a public interface: renaming one is a breaking change.
/// </para>
/// </summary>
internal sealed class MqttTopics
{
    /// <summary>The device segment <c>D</c> of the contract.</summary>
    public const string Device = "charger";

    public const string Online = "online";
    public const string Offline = "offline";

    public MqttTopics(MqttOptions options)
    {
        var prefix = options.EffectiveTopicPrefix;
        var discoveryPrefix = options.EffectiveDiscoveryPrefix;

        DeviceId = ToId($"{prefix}_{Device}");
        Status = $"{prefix}/status";
        Availability = $"{prefix}/{Device}/availability";
        State = $"{prefix}/{Device}/state";
        CommandPrefix = $"{prefix}/{Device}/set/";
        CommandFilter = CommandPrefix + "+";
        Discovery = $"{discoveryPrefix}/device/{DeviceId}/config";
        HomeAssistantStatus = $"{discoveryPrefix}/status";
    }

    /// <summary><c>&lt;TopicPrefix&gt;_charger</c>. No serial number, so replacing the charger keeps the entities.</summary>
    public string DeviceId { get; }

    /// <summary>The hub itself: <c>online</c> / <c>offline</c>; <c>offline</c> is also the last will.</summary>
    public string Status { get; }

    /// <summary>The source (the charger): <c>online</c> while it delivers data.</summary>
    public string Availability { get; }

    /// <summary>One flat JSON object with every value.</summary>
    public string State { get; }

    /// <summary><c>P/charger/set/</c>; the command key follows.</summary>
    public string CommandPrefix { get; }

    /// <summary><c>P/charger/set/+</c>.</summary>
    public string CommandFilter { get; }

    /// <summary>The device-based discovery topic.</summary>
    public string Discovery { get; }

    /// <summary>Home Assistant's birth / last-will topic.</summary>
    public string HomeAssistantStatus { get; }

    public string Command(string key) => CommandPrefix + key;

    /// <summary>Home Assistant ids and discovery topic segments allow only <c>[a-zA-Z0-9_-]</c>.</summary>
    private static string ToId(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        }

        return builder.ToString();
    }
}
