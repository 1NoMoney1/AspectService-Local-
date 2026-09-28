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
    public static Parameter Primary(ParameterCore core, IMeasure measure, FixationPolicy fixation) =>
        new(core, new ParameterCoupling(measure, SensorCoupling.Instance), new ParameterTemporal(fixation));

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

    /// <summary>Значение параметра на заданный момент времени, восстановленное по истории.</summary>
    public double? ValueAt(DateTimeOffset time) =>
        Temporal.ValueAt(time, Core.Type == ParameterType.Real ? InterpolationMode.Linear : InterpolationMode.Step);

    internal void SetExpertValue(double? value)
    {
        if (value is { } v && (!Core.Conforms(v) || !Core.IsInDomain(v)))
            throw new ArgumentOutOfRangeException(
                nameof(value), value, $"Экспертное значение параметра «{Id}» вне области определения [{Core.Min}; {Core.Max}].");

        Coupling.SetExpertValue(value);
    }

    /// <summary>Принимает новое значение vm. Устаревшие значения игнорируются.</summary>
    /// <returns><c>true</c>, если значение принято.</returns>
    internal bool Accept(double value, DateTimeOffset timestamp)
    {
        if (!Core.Conforms(value))
            throw new ArgumentException($"Значение {value} не соответствует типу {Core.Type} параметра «{Id}».", nameof(value));
        if (Temporal.IsStale(timestamp))
            return false;

        Temporal.Observe(new ParameterSample(timestamp, value));
        Coupling.SetMeasuredValue(value);
        return true;
    }
}
