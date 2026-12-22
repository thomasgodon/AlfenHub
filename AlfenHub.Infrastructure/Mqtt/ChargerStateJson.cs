using System.Buffers;
using System.Text;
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
/// mean an idle charger produces the same text every second, which is what the publish policy
/// compares.
/// </para>
/// </summary>
internal static class ChargerStateJson
{
    public static string Build(Charger charger)
        => Build(charger, MqttEntityCatalog.For(MqttEntityCatalog.SocketCount(charger)));

    public static string Build(Charger charger, IReadOnlyList<MqttEntity> entities)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var entity in entities)
            {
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
