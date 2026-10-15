using System.Buffers;
using System.Text.Json;

namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Полезная нагрузка сообщения с измерением: <c>{ "value": 22.4, "timestamp": "2026-09-28T12:00:00Z" }</c>.
/// Метка времени необязательна: если её нет, используется время получения.
/// </summary>
public sealed record ReadingPayload(double? Value, DateTimeOffset? Timestamp)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static bool TryParse(ReadOnlySequence<byte> utf8, out double value, out DateTimeOffset? timestamp)
    {
        value = 0;
        timestamp = null;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            if (JsonSerializer.Deserialize<ReadingPayload>(ref reader, Json) is not { Value: { } v } payload)
                return false;

            value = v;
            timestamp = payload.Timestamp;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
