namespace AspectService.Domain.Model.Coupling;

/// <summary>
/// Мера M, определяющая невязку Δ = f_M(ve, vm).
/// </summary>
public interface IMeasure
{
    /// <summary>Единица измерения невязки: размерность параметра или «%».</summary>
    string Unit(ParameterCore core);

    /// <summary>Невязка между экспертным и измеренным значениями; <c>null</c>, если она не определена.</summary>
    double? Compute(double expert, double measured);
}
