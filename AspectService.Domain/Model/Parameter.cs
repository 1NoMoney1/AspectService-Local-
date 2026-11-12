using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Model;

/// <summary>
/// Параметр многоаспектной параметрической модели P = ⟨P_Core, P_C, P_t⟩.
/// </summary>
public sealed class Parameter
{
    private Parameter(ParameterCore core, ParameterCoupling coupling, ParameterTemporal temporal)
    {
        Core = core;
        Coupling = coupling;
        Temporal = temporal;
    }

    /// <summary>Первичный параметр: vm поступает от датчика.</summary>
    /// <param name="source">Точка данных устройства, к которой привязан параметр; <c>null</c> - не привязан.</param>
    public static Parameter Primary(ParameterCore core, IMeasure measure, FixationPolicy fixation, DataSource? source = null) =>
        new(core, new ParameterCoupling(measure, new SensorCoupling(source)), new ParameterTemporal(fixation));

    /// <summary>Вторичный параметр: vm вычисляет оператор Eval.</summary>
    public static Parameter Secondary(ParameterCore core, IMeasure measure, FixationPolicy fixation, EvalCoupling eval) =>
        new(core, new ParameterCoupling(measure, eval), new ParameterTemporal(fixation));

    public string Id => Core.Id;

    /// <summary>P_Core.</summary>
    public ParameterCore Core { get; }

    /// <summary>P_C.</summary>
    public ParameterCoupling Coupling { get; }

    /// <summary>P_t.</summary>
    public ParameterTemporal Temporal { get; }

    public ParameterKind Kind => Coupling.Operator is EvalCoupling ? ParameterKind.Secondary : ParameterKind.Primary;

    /// <summary>Точка данных устройства, от которой приходит vm; у вторичного параметра всегда <c>null</c>.</summary>
    public DataSource? Source => (Coupling.Operator as SensorCoupling)?.Source;

    /// <summary>Способ интерполяции истории: линейный для Real, ступенчатый для Integer и Boolean.</summary>
    public InterpolationMode Interpolation =>
        Core.Type == ParameterType.Real ? InterpolationMode.Linear : InterpolationMode.Step;

    /// <summary>Значение параметра на заданный момент времени, восстановленное по истории.</summary>
    public double? ValueAt(DateTimeOffset time) => Temporal.ValueAt(time, Interpolation);

    internal void SetExpertValue(double? value)
    {
        if (value is { } v && (!Core.Conforms(v) || !Core.IsInDomain(v)))
            throw new ArgumentOutOfRangeException(
                nameof(value), value, $"Экспертное значение параметра «{Id}» вне области определения [{Core.Min}; {Core.Max}].");

        Coupling.SetExpertValue(value);
    }

    internal void SetSource(DataSource? source)
    {
        if (Coupling.Operator is not SensorCoupling sensor)
            throw new InvalidOperationException(
                $"Параметр «{Id}» вторичный: его значение вычисляет оператор Eval, к устройству он не привязывается.");

        sensor.SetSource(source);
    }

    /// <summary>Принимает новое значение vm. Устаревшие значения игнорируются.</summary>
    internal Acceptance Accept(double value, DateTimeOffset timestamp)
    {
        if (!Core.Conforms(value))
            throw new ArgumentException($"Значение {value} не соответствует типу {Core.Type} параметра «{Id}».", nameof(value));
        if (Temporal.IsStale(timestamp))
            return Acceptance.Stale;

        var fixedInHistory = Temporal.Observe(new ParameterSample(timestamp, value));
        Coupling.SetMeasuredValue(value);
        return fixedInHistory ? Acceptance.Fixed : Acceptance.Accepted;
    }

    /// <summary>Загружает сохранённую историю; последнее значение становится текущим vm.</summary>
    internal void Restore(IReadOnlyList<ParameterSample> history)
    {
        foreach (var sample in history)
        {
            if (!Core.Conforms(sample.Value))
                throw new ArgumentException(
                    $"В сохранённой истории параметра «{Id}» значение {sample.Value} не соответствует типу {Core.Type}.",
                    nameof(history));
        }

        Temporal.Restore(history);
        if (history.Count > 0)
            Coupling.SetMeasuredValue(history[^1].Value);
    }
}

/// <summary>Результат приёма значения параметром.</summary>
internal enum Acceptance
{
    /// <summary>Значение устарело и проигнорировано.</summary>
    Stale,

    /// <summary>Значение стало текущим, но в историю не зафиксировано.</summary>
    Accepted,

    /// <summary>Значение стало текущим и зафиксировано в истории.</summary>
    Fixed,
}
