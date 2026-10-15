namespace AspectService.Domain.Model.Qualimetry;

/// <summary>Какие отклонения от экспертного значения учитываются при оценке.</summary>
public enum ThresholdDirection
{
    /// <summary>Отклонения в обе стороны: сравнивается |Δ|.</summary>
    Both,

    /// <summary>Только превышение: сравнивается Δ (например, температура, вибрация).</summary>
    Upper,

    /// <summary>Только занижение: сравнивается −Δ.</summary>
    Lower,
}
