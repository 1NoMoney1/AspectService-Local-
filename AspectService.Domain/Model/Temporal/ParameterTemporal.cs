namespace AspectService.Domain.Model.Temporal;

/// <summary>
/// Темпоральная часть параметра P_t = ⟨V_temp, ⋃V(t_i), E⟩.
/// </summary>
public sealed class ParameterTemporal
{
    private readonly List<ParameterSample> _history = new();

    public ParameterTemporal(FixationPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>E - событие фиксации значения.</summary>
    public FixationPolicy Policy { get; }

    /// <summary>V_temp - текущее значение и момент его получения; <c>null</c>, пока значений не было.</summary>
    public ParameterSample? Current { get; private set; }

    /// <summary>⋃V(t_i) - зафиксированные значения в порядке возрастания времени.</summary>
    public IReadOnlyList<ParameterSample> History => _history;

    /// <summary>Самый поздний известный момент времени: текущего значения или последней фиксации.</summary>
    public DateTimeOffset? LastTimestamp
    {
        get
        {
            var lastFixed = _history.Count > 0 ? _history[^1].Timestamp : (DateTimeOffset?)null;
            return (Current?.Timestamp, lastFixed) switch
            {
                (null, var f) => f,
                (var c, null) => c,
                (var c, var f) => c > f ? c : f,
            };
        }
    }

    /// <summary>
    /// Значение устарело, если оно получено раньше уже известных. Такие значения не принимаются,
    /// чтобы история оставалась упорядоченной по времени.
    /// </summary>
    public bool IsStale(DateTimeOffset timestamp) => timestamp < LastTimestamp;

    /// <summary>
    /// Принимает новое текущее значение и фиксирует его в истории, если наступило событие E.
    /// </summary>
    /// <returns><c>true</c>, если значение зафиксировано в истории.</returns>
    internal bool Observe(ParameterSample sample)
    {
        if (IsStale(sample.Timestamp))
            throw new ArgumentOutOfRangeException(nameof(sample), sample.Timestamp, "Значение получено раньше уже известных.");

        Current = sample;

        if (!Policy.ShouldFix(LastFixed, sample))
            return false;

        _history.Add(sample);
        return true;
    }

    /// <summary>
    /// Срабатывание таймера при отсутствии измерений: если интервал истёк и с последней фиксации,
    /// и с последнего измерения, текущее значение фиксируется на момент <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Пока измерения поступают, таймер проверяется при каждом из них (<see cref="Observe"/>).
    /// Иначе фиксация на момент <paramref name="now"/> могла бы опередить измерение, которое
    /// снято раньше, но ещё не дошло, и оно было бы отброшено как устаревшее.
    /// </remarks>
    /// <returns><c>true</c>, если значение зафиксировано в истории.</returns>
    internal bool Tick(DateTimeOffset now)
    {
        if (Current is not { } current || LastFixed is not { } lastFixed || IsStale(now))
            return false;
        if (!Policy.IsTimerElapsed(lastFixed, now) || !Policy.IsTimerElapsed(current, now))
            return false;

        _history.Add(new ParameterSample(now, current.Value));
        return true;
    }

    /// <summary>
    /// Восстанавливает значение параметра на момент <paramref name="time"/> по истории и текущему значению.
    /// Между точками значение интерполируется, после последней точки сохраняется последнее значение.
    /// </summary>
    /// <returns><c>null</c>, если момент раньше первого известного значения.</returns>
    public double? ValueAt(DateTimeOffset time, InterpolationMode mode)
    {
        var points = new List<ParameterSample>(_history);
        if (Current is { } current && (points.Count == 0 || current.Timestamp > points[^1].Timestamp))
            points.Add(current);

        return Interpolate(points, time, mode);
    }

    /// <summary>
    /// Значение на момент <paramref name="time"/> по точкам, упорядоченным по времени. Используется
    /// и для истории в памяти, и для значений, прочитанных из хранилища.
    /// </summary>
    /// <returns><c>null</c>, если точек нет или момент раньше первой точки.</returns>
    public static double? Interpolate(IReadOnlyList<ParameterSample> points, DateTimeOffset time, InterpolationMode mode)
    {
        if (points.Count == 0 || time < points[0].Timestamp)
            return null;

        var index = LastIndexAtOrBefore(points, time);
        var left = points[index];
        if (left.Timestamp == time || index == points.Count - 1 || mode == InterpolationMode.Step)
            return left.Value;

        var right = points[index + 1];
        var fraction = (time - left.Timestamp) / (right.Timestamp - left.Timestamp);
        return left.Value + (right.Value - left.Value) * fraction;
    }

    /// <summary>
    /// Загружает сохранённую историю в параметр, у которого ещё нет значений.
    /// Последнее значение истории становится текущим.
    /// </summary>
    internal void Restore(IReadOnlyList<ParameterSample> history)
    {
        if (Current is not null || _history.Count > 0)
            throw new InvalidOperationException("История восстанавливается только в параметр без значений.");
        for (var i = 1; i < history.Count; i++)
        {
            if (history[i].Timestamp < history[i - 1].Timestamp)
                throw new ArgumentException("Сохранённая история не упорядочена по времени.", nameof(history));
        }

        if (history.Count == 0)
            return;

        _history.AddRange(history);
        Current = history[^1];
    }

    /// <summary>
    /// Удаляет из памяти значения старше <paramref name="cutoff"/>. Последнее зафиксированное
    /// значение остаётся всегда: от него отсчитываются таймер и Δ_min.
    /// </summary>
    /// <returns>Количество удалённых значений.</returns>
    internal int TrimBefore(DateTimeOffset cutoff)
    {
        var count = 0;
        while (count < _history.Count - 1 && _history[count].Timestamp < cutoff)
            count++;

        _history.RemoveRange(0, count);
        return count;
    }

    private ParameterSample? LastFixed => _history.Count > 0 ? _history[^1] : null;

    private static int LastIndexAtOrBefore(IReadOnlyList<ParameterSample> points, DateTimeOffset time)
    {
        int lo = 0, hi = points.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (points[mid].Timestamp <= time)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo;
    }
}
