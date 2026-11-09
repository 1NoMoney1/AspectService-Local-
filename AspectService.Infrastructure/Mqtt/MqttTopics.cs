namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Схема топиков устройств: <c>{prefix}/{deviceId}/{aspectId}/{parameterId}</c>,
/// например <c>aspect/devices/pump-01/electrical/current</c>. Команда в точку данных
/// публикуется в топик точки с окончанием <c>/set</c>.
/// </summary>
/// <remarks>
/// Устройство MQTT может публиковать данные в любой топик: он указывается в привязке параметра.
/// Схема обязательна только для шлюза сбора: он публикует значения устройств других протоколов
/// в топики по этой схеме, а команды им принимает из топиков с окончанием <c>/set</c>.
/// </remarks>
public static class MqttTopics
{
    /// <summary>Окончание топика команды.</summary>
    public const string CommandSuffix = "set";

    public static string Build(string prefix, string deviceId, string aspectId, string parameterId) =>
        $"{Normalize(prefix)}/{deviceId}/{aspectId}/{parameterId}";

    /// <summary>Фильтр подписки на все параметры всех устройств или одного устройства.</summary>
    public static string Filter(string prefix, string deviceId = "+") => $"{Normalize(prefix)}/{deviceId}/+/+";

    /// <summary>Топик команды в точку данных с топиком <paramref name="topic"/>.</summary>
    public static string Command(string topic) => $"{topic}/{CommandSuffix}";

    /// <summary>Фильтр подписки на команды всем параметрам по схеме.</summary>
    public static string CommandFilter(string prefix) => Command(Filter(prefix));

    /// <summary>Топик, в который можно публиковать: непустой, без символов подстановки и пустых уровней.</summary>
    public static bool IsValidTopic(string topic) =>
        !string.IsNullOrWhiteSpace(topic)
        && topic.IndexOfAny(['+', '#', '\0']) < 0
        && topic.Split('/').All(level => level.Length > 0);

    public static bool TryParse(string prefix, string topic, out string deviceId, out string aspectId, out string parameterId) =>
        TryParse(prefix, topic, 3, out deviceId, out aspectId, out parameterId);

    /// <summary>Разбирает топик команды по схеме: <c>{prefix}/{deviceId}/{aspectId}/{parameterId}/set</c>.</summary>
    public static bool TryParseCommand(string prefix, string topic, out string deviceId, out string aspectId, out string parameterId) =>
        TryParse(prefix, topic, 4, out deviceId, out aspectId, out parameterId);

    private static bool TryParse(string prefix, string topic, int levels, out string deviceId, out string aspectId, out string parameterId)
    {
        deviceId = aspectId = parameterId = string.Empty;

        var start = Normalize(prefix) + "/";
        if (!topic.StartsWith(start, StringComparison.Ordinal))
            return false;

        var parts = topic[start.Length..].Split('/');
        if (parts.Length != levels || parts.Any(string.IsNullOrEmpty) || (levels == 4 && parts[3] != CommandSuffix))
            return false;

        (deviceId, aspectId, parameterId) = (parts[0], parts[1], parts[2]);
        return true;
    }

    private static string Normalize(string prefix) => prefix.TrimEnd('/');
}
