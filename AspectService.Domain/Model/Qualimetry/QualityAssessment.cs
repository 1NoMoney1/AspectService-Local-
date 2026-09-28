namespace AspectService.Domain.Model.Qualimetry;

/// <summary>Оценка одного параметра.</summary>
/// <param name="Residual">Невязка Δ на момент оценки.</param>
/// <param name="Reason">Пояснение, по какому правилу получен статус.</param>
public sealed record ParameterQuality(string ParameterId, QualityStatus Status, double? Residual, string Reason);

/// <summary>
/// Оценка объекта: худший статус среди его параметров и подсистем, оценки каждого параметра
/// и каждой подсистемы.
/// </summary>
public sealed record TwinQuality(string TwinId, QualityStatus Status, IReadOnlyList<ParameterQuality> Parameters)
{
    public IReadOnlyList<TwinQuality> Subsystems { get; init; } = [];
}
