using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlfenHub.Domain.Charging;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>What the charger says about itself; goes into the device block of discovery.</summary>
internal sealed record ChargerIdentity(string Manufacturer, string Model, string SerialNumber, string FirmwareVersion)
{
    public static ChargerIdentity From(Charger charger)
        => new(charger.Manufacturer, charger.PlatformType, charger.SerialNumber, charger.FirmwareVersion);
}

/// <summary>
/// Everything the discovery payload depends on. Two equal inputs give the same payload, so the
/// session sends discovery again exactly when this changes (a firmware update, for example).
/// </summary>
/// <param name="SocketCount">One or two: socket 2 is announced only when the station reports it.</param>
/// <param name="MaxCurrentLimit">
/// The upper limit of the max-current number, in A: its <c>max</c> here and the bound the hub
/// enforces. Null: no usable limit, so the number is not announced.
/// </param>
internal sealed record DiscoveryInput(ChargerIdentity Identity, int SocketCount, double? MaxCurrentLimit);

/// <summary>
/// Pure function to the payload of Home Assistant's device-based discovery
/// (<c>&lt;DiscoveryPrefix&gt;/device/&lt;device id&gt;/config</c>): one message for the whole device, its
/// components built from <see cref="MqttEntityCatalog"/>.
/// <para>
/// Rules of the shared contract: component key = state JSON key; <c>unique_id</c> =
/// <c>&lt;device id&gt;_&lt;key&gt;</c> and never changes; the hub does NOT set entity ids (no
/// <c>default_entity_id</c>, no <c>object_id</c>) - Home Assistant derives them and the user may
/// rename them; a number takes its state from the shared state topic, so it is never optimistic.
/// </para>
/// </summary>
internal static class DiscoveryPayloadBuilder
{
    public const string DeviceName = "Alfen charger";

    /// <summary>The max-current number accepts fractions; the hub forwards the float unchanged.</summary>
    public const double MaxCurrentStep = 0.1;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // Keeps "°C" and the Jinja templates readable on the wire; MQTT payloads are UTF-8, not HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Build(DiscoveryInput input, MqttTopics topics, HubInfo hub)
    {
        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();

            WriteDevice(writer, input.Identity, topics);
            WriteOrigin(writer, hub);

            // Shared by every component. Both must be online: the hub itself and the charger.
            writer.WriteStartArray("availability");
            WriteAvailabilityTopic(writer, topics.Status);
            WriteAvailabilityTopic(writer, topics.Availability);
            writer.WriteEndArray();
            writer.WriteString("availability_mode", "all");
            writer.WriteString("state_topic", topics.State);

            writer.WriteStartObject("cmps");
            foreach (var entity in MqttEntityCatalog.For(input.SocketCount))
            {
                if (entity.Definition.IsCommand && input.MaxCurrentLimit is null)
                {
                    continue;
                }

                WriteComponent(writer, entity, input, topics);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// On a single-socket station the names are as in the catalogue ("Charging power"). On a
    /// two-socket station every socket entity gets the prefix "Socket 1" / "Socket 2". Keys and
    /// unique ids always carry the socket number, so they do not depend on this.
    /// </summary>
    public static string EntityName(MqttEntity entity, int socketCount)
    {
        var name = entity.Definition.Name;
        if (entity.SocketId is not { } socketId || socketCount < 2)
        {
            return name;
        }

        return $"Socket {socketId} {char.ToLowerInvariant(name[0])}{name[1..]}";
    }

    private static void WriteDevice(Utf8JsonWriter writer, ChargerIdentity identity, MqttTopics topics)
    {
        writer.WriteStartObject("dev");
        writer.WriteStartArray("ids");
        writer.WriteStringValue(topics.DeviceId);
        writer.WriteEndArray();
        writer.WriteString("name", DeviceName);
        WriteIfKnown(writer, "mf", identity.Manufacturer);
        WriteIfKnown(writer, "mdl", identity.Model);
        WriteIfKnown(writer, "sn", identity.SerialNumber);
        WriteIfKnown(writer, "sw", identity.FirmwareVersion);
        writer.WriteEndObject();
    }

    private static void WriteOrigin(Utf8JsonWriter writer, HubInfo hub)
    {
        writer.WriteStartObject("o");
        writer.WriteString("name", hub.Name);
        writer.WriteString("sw", hub.Version);
        writer.WriteString("url", hub.Url);
        writer.WriteEndObject();
    }

    private static void WriteAvailabilityTopic(Utf8JsonWriter writer, string topic)
    {
        writer.WriteStartObject();
        writer.WriteString("topic", topic);
        writer.WriteEndObject();
    }

    private static void WriteComponent(Utf8JsonWriter writer, MqttEntity entity, DiscoveryInput input, MqttTopics topics)
    {
        var definition = entity.Definition;

        writer.WriteStartObject(entity.Key);
        writer.WriteString("p", Platform(definition.Platform));
        writer.WriteString("unique_id", $"{topics.DeviceId}_{entity.Key}");
        writer.WriteString("name", EntityName(entity, input.SocketCount));
        WriteIfKnown(writer, "unit_of_measurement", definition.Unit);
        WriteIfKnown(writer, "device_class", definition.DeviceClass);
        WriteIfKnown(writer, "state_class", definition.StateClass);

        if (definition.Options is { } options)
        {
            writer.WriteStartArray("options");
            foreach (var option in options)
            {
                writer.WriteStringValue(option);
            }

            writer.WriteEndArray();
        }

        if (definition.SuggestedDisplayPrecision is { } precision)
        {
            writer.WriteNumber("suggested_display_precision", precision);
        }

        switch (definition.Platform)
        {
            case MqttPlatform.BinarySensor:
                // The state JSON holds true, false or null. A Home Assistant template renders those
                // as "True", "False" and "None"; "None" sets a binary sensor to unknown.
                writer.WriteString("payload_on", "True");
                writer.WriteString("payload_off", "False");
                break;

            case MqttPlatform.Number:
                writer.WriteNumber("min", 0);
                writer.WriteNumber("max", input.MaxCurrentLimit!.Value);
                writer.WriteNumber("step", MaxCurrentStep);
                writer.WriteString("command_topic", topics.Command(entity.Key));
                break;
        }

        // A JSON null renders as "None", which Home Assistant shows as unknown.
        writer.WriteString("value_template", $"{{{{ value_json.{entity.Key} }}}}");

        if (!definition.EnabledByDefault)
        {
            writer.WriteBoolean("enabled_by_default", false);
        }

        if (definition.Diagnostic)
        {
            writer.WriteString("entity_category", "diagnostic");
        }

        writer.WriteEndObject();
    }

    private static string Platform(MqttPlatform platform) => platform switch
    {
        MqttPlatform.BinarySensor => "binary_sensor",
        MqttPlatform.Number => "number",
        _ => "sensor"
    };

    private static void WriteIfKnown(Utf8JsonWriter writer, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            writer.WriteString(name, value);
        }
    }
}
