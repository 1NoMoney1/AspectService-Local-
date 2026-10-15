namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Схема топиков: <c>{prefix}/{deviceId}/{aspectId}/{parameterId}</c>,
/// например <c>aspect/devices/pump-01/electrical/current</c>.
/// </summary>
public static class MqttTopics
{
    public static string Build(string prefix, string deviceId, string aspectId, string parameterId) =>
        $"{Normalize(prefix)}/{deviceId}/{aspectId}/{parameterId}";

    /// <summary>Фильтр подписки на все параметры всех устройств или одного устройства.</summary>
    public static string Filter(string prefix, string deviceId = "+") => $"{Normalize(prefix)}/{deviceId}/+/+";

    public static bool TryParse(string prefix, string topic, out string deviceId, out string aspectId, out string parameterId)
    {
        deviceId = aspectId = parameterId = string.Empty;

        var start = Normalize(prefix) + "/";
        if (!topic.StartsWith(start, StringComparison.Ordinal))
            return false;

        var parts = topic[start.Length..].Split('/');
        if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty))
            return false;

        (deviceId, aspectId, parameterId) = (parts[0], parts[1], parts[2]);
        return true;
    }

    private static string Normalize(string prefix) => prefix.TrimEnd('/');
}
