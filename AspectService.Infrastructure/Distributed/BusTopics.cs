namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Служебные топики распределённого режима (по умолчанию <c>root</c> = <c>aspect</c>). Измерения устройств
/// идут по своей схеме <c>aspect/devices/...</c> (<see cref="Mqtt.MqttTopics"/>), а здесь - результаты узлов:
/// <list type="bullet">
/// <item><c>{root}/twins/{twinId}/values/{parameterId}</c> - текущее значение vm параметра (retained);</item>
/// <item><c>{root}/twins/{twinId}/settings/{parameterId}</c> - экспертное значение и критерий оценки (retained);</item>
/// <item><c>{root}/twins/{twinId}/history/{parameterId}</c> - зафиксированное значение для архива (QoS 1);</item>
/// <item><c>{root}/twins/{twinId}/sources/{parameterId}</c> - привязка параметра к точке данных устройства (retained):
/// по ним шлюз сбора узнаёт, какие точки опрашивать;</item>
/// <item><c>{root}/twins/{twinId}/quality</c> - общая оценка двойника (retained);</item>
/// <item><c>{root}/nodes/{nodeId}</c> - узел, его роль и состав; при обрыве связи брокер публикует «offline» (retained, LWT);</item>
/// <item><c>{root}/simulators/{deviceId}/fault</c> - команда симулятору внедрить неисправность (QoS 1).</item>
/// </list>
/// </summary>
public static class BusTopics
{
    /// <summary>Текущие значения параметров.</summary>
    public const string Values = "values";

    /// <summary>Экспертные значения и критерии оценки.</summary>
    public const string Settings = "settings";

    /// <summary>Зафиксированные значения для архива.</summary>
    public const string History = "history";

    /// <summary>Привязки параметров к точкам данных устройств.</summary>
    public const string Sources = "sources";

    public static string TwinParameter(string root, string twinId, string kind, string parameterId) =>
        $"{Normalize(root)}/twins/{twinId}/{kind}/{parameterId}";

    /// <summary>Фильтр: все параметры одного двойника.</summary>
    public static string TwinParameters(string root, string twinId, string kind) =>
        $"{Normalize(root)}/twins/{twinId}/{kind}/+";

    /// <summary>Фильтр: все параметры всех двойников.</summary>
    public static string AllTwinParameters(string root, string kind) =>
        $"{Normalize(root)}/twins/+/{kind}/+";

    public static string TwinQuality(string root, string twinId) => $"{Normalize(root)}/twins/{twinId}/quality";

    public static string Node(string root, string nodeId) => $"{Normalize(root)}/nodes/{nodeId}";

    public static string AllNodes(string root) => $"{Normalize(root)}/nodes/+";

    public static string SimulatorFault(string root, string deviceId) => $"{Normalize(root)}/simulators/{deviceId}/fault";

    public static string AllSimulatorFaults(string root) => $"{Normalize(root)}/simulators/+/fault";

    public static bool TryParseTwinParameter(string root, string topic, out string twinId, out string kind, out string parameterId)
    {
        twinId = kind = parameterId = string.Empty;
        if (!TrySplit(root, "twins", topic, 3, out var parts))
            return false;

        (twinId, kind, parameterId) = (parts[0], parts[1], parts[2]);
        return true;
    }

    public static bool TryParseNode(string root, string topic, out string nodeId)
    {
        nodeId = string.Empty;
        if (!TrySplit(root, "nodes", topic, 1, out var parts))
            return false;

        nodeId = parts[0];
        return true;
    }

    public static bool TryParseSimulatorFault(string root, string topic, out string deviceId)
    {
        deviceId = string.Empty;
        if (!TrySplit(root, "simulators", topic, 2, out var parts) || parts[1] != "fault")
            return false;

        deviceId = parts[0];
        return true;
    }

    private static bool TrySplit(string root, string section, string topic, int count, out string[] parts)
    {
        parts = [];
        var start = $"{Normalize(root)}/{section}/";
        if (!topic.StartsWith(start, StringComparison.Ordinal))
            return false;

        parts = topic[start.Length..].Split('/');
        return parts.Length == count && !parts.Any(string.IsNullOrEmpty);
    }

    private static string Normalize(string root) => root.TrimEnd('/');
}
