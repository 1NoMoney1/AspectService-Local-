namespace AspectService.Domain.Model.Qualimetry;

/// <summary>
/// Критерий оценки параметра по невязке. Пороги задаются в единицах меры M
/// (в единицах параметра для абсолютной меры, в процентах для относительной).
/// Порог считается превышенным при строгом неравенстве.
/// </summary>
public sealed record QualityCriterion
{
    public QualityCriterion(string parameterId, double warning, double critical, ThresholdDirection direction = ThresholdDirection.Both)
    {
        if (!(warning >= 0 && double.IsFinite(warning)))
            throw new ArgumentOutOfRangeException(nameof(warning), warning, "Порог предупреждения должен быть неотрицательным.");
        if (!(critical >= warning && double.IsFinite(critical)))
            throw new ArgumentOutOfRangeException(nameof(critical), critical, "Критический порог не может быть меньше порога предупреждения.");

        ParameterId = parameterId;
        Warning = warning;
        Critical = critical;
        Direction = direction;
    }

    public string ParameterId { get; }

    public double Warning { get; }

    public double Critical { get; }

    public ThresholdDirection Direction { get; }

    /// <summary>Отклонение, которое сравнивается с порогами, с учётом направления.</summary>
    public double Deviation(double residual) => Direction switch
    {
        ThresholdDirection.Upper => residual,
        ThresholdDirection.Lower => -residual,
        _ => Math.Abs(residual),
    };

    public QualityStatus Classify(double residual)
    {
        var deviation = Deviation(residual);
        if (deviation > Critical)
            return QualityStatus.Critical;
        return deviation > Warning ? QualityStatus.Warning : QualityStatus.Normal;
    }
}
