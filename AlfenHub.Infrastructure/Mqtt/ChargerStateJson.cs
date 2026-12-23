using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlfenHub.Domain.Charging;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// Pure function from a charger snapshot to the payload of <c>P/charger/state</c>: one flat JSON
/// object with every catalogue key, in the catalogue's fixed order.
/// <para>
/// Keys are <c>snake_case</c>; numbers are JSON numbers in the unit the entity declares, already
/// rounded; a value the hub does not know is written out as <c>null</c>, never <c>0</c>; the
/// charging state is there twice, as text and as <c>_code</c>. The fixed order and the rounding
/// mean an idle charger produces the same text every second - apart from the volatile values,
/// which is why the publish policy compares <see cref="BuildStable"/>.
/// </para>
/// </summary>
internal static class ChargerStateJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // Keeps the "+" of a UTC offset ("+02:00") readable on the wire; MQTT payloads are UTF-8, not HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Build(Charger charger)
        => Build(charger, MqttEntityCatalog.For(MqttEntityCatalog.SocketCount(charger)));

    public static string Build(Charger charger, IReadOnlyList<MqttEntity> entities)
        => Write(charger, entities, includeVolatile: true);

    /// <summary>
    /// The same object without the volatile values (<see cref="MqttEntityDefinition.Volatile"/>:
    /// uptime, the station clock, a countdown). It is never published: it is what the publish policy
    /// compares, so that a value that ticks every second does not cause a message every second.
    /// </summary>
    public static string BuildStable(Charger charger)
        => Write(charger, MqttEntityCatalog.For(MqttEntityCatalog.SocketCount(charger)), includeVolatile: false);

    private static string Write(Charger charger, IReadOnlyList<MqttEntity> entities, bool includeVolatile)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();

            foreach (var entity in entities)
            {
                if (entity.Definition.Volatile && !includeVolatile)
                {
                    continue;
                }

                writer.WritePropertyName(entity.Key);

                switch (entity.Read(charger))
                {
                    case null:
                        writer.WriteNullValue();
                        break;
                    case long whole:
                        writer.WriteNumberValue(whole);
                        break;
                    case double number:
                        writer.WriteNumberValue(number);
                        break;
                    case bool flag:
                        writer.WriteBooleanValue(flag);
                        break;
                    case string text:
                        writer.WriteStringValue(text);
                        break;
                    case var other:
                        throw new InvalidOperationException(
                            $"Entity '{entity.Key}' produced a {other.GetType().Name}; the catalogue must return long, double, bool, string or null.");
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
