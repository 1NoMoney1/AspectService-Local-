namespace AspectService.Domain.Model.Temporal;

/// <summary>
/// Событие E, при котором текущее значение V_temp фиксируется в истории:
/// срабатывание таймера через заданный интервал и/или изменение значения на |Δ| &gt; Δ_min.
/// </summary>
public sealed record FixationPolicy
{
    public FixationPolicy(TimeSpan? interval, double? deltaMin)
    {
        if (interval is null && deltaMin is null)
            throw new ArgumentException("Нужно задать интервал таймера, Δ_min или оба условия.");
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "Интервал таймера должен быть больше нуля.");
        if (deltaMin is { } d && !(d > 0 && double.IsFinite(d)))
            throw new ArgumentOutOfRangeException(nameof(deltaMin), deltaMin, "Δ_min должна быть больше нуля.");

        Interval = interval;
        DeltaMin = deltaMin;
    }

    /// <summary>Интервал таймера.</summary>
    public TimeSpan? Interval { get; }

    /// <summary>Δ_min &gt; 0 — минимальное изменение значения, которое фиксируется.</summary>
    public double? DeltaMin { get; }

    /// <summary>Нужно ли зафиксировать новое значение с учётом последнего зафиксированного.</summary>
    public bool ShouldFix(ParameterSample? lastFixed, ParameterSample candidate)
    {
        if (lastFixed is not { } last)
            return true;

        return IsTimerElapsed(last, candidate.Timestamp)
            || (DeltaMin is { } deltaMin && Math.Abs(candidate.Value - last.Value) > deltaMin);
    }

    /// <summary>Истёк ли интервал таймера с момента последней фиксации.</summary>
    public bool IsTimerElapsed(ParameterSample lastFixed, DateTimeOffset now) =>
        Interval is { } interval && now - lastFixed.Timestamp >= interval;
}
