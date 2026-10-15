namespace AspectService.Domain.Model.Coupling;

/// <summary>
/// Сопряжение параметра P_C = ⟨ve, vm, Δ, M, C⟩.
/// Значения изменяются только через <see cref="Parameter"/> и <see cref="TwinObject"/>,
/// чтобы vm всегда совпадало с текущим значением темпоральной части.
/// </summary>
public sealed class ParameterCoupling
{
    public ParameterCoupling(IMeasure measure, CouplingOperator @operator)
    {
        Measure = measure;
        Operator = @operator;
    }

    /// <summary>ve - экспертное (заданное) значение.</summary>
    public double? ExpertValue { get; private set; }

    /// <summary>vm - измеренное или вычисленное значение.</summary>
    public double? MeasuredValue { get; private set; }

    /// <summary>M - мера невязки.</summary>
    public IMeasure Measure { get; }

    /// <summary>C - оператор сопряжения.</summary>
    public CouplingOperator Operator { get; }

    /// <summary>Δ = f_M(ve, vm); <c>null</c>, пока не известно одно из значений.</summary>
    public double? Residual =>
        ExpertValue is { } ve && MeasuredValue is { } vm ? Measure.Compute(ve, vm) : null;

    internal void SetExpertValue(double? value) => ExpertValue = value;

    internal void SetMeasuredValue(double value) => MeasuredValue = value;
}
