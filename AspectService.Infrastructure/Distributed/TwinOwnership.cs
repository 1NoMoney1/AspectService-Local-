namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Какие двойники ведёт этот процесс. Двойник, который ведёт узел, получает измерения от устройств,
/// вычисляет Eval и оценку, хранит настройки и отдаёт REST API. Остальные двойники в хранилище узла -
/// реплики подсистем, которые ведут другие узлы: их значения и настройки приходят по MQTT.
/// </summary>
public sealed class TwinOwnership
{
    private readonly HashSet<string>? _owned;

    /// <param name="owned">Двойники узла; <c>null</c> - все двойники (монолит).</param>
    public TwinOwnership(IEnumerable<string>? owned)
    {
        _owned = owned?.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Монолит: процесс ведёт все двойники, реплик нет.</summary>
    public static TwinOwnership All { get; } = new(null);

    /// <summary>Двойники узла; <c>null</c> - все двойники.</summary>
    public IReadOnlyCollection<string>? Owned => _owned;

    public bool Owns(string twinId) => _owned is null || _owned.Contains(twinId);
}
