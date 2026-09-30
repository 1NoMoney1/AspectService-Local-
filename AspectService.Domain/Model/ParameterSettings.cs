using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Domain.Model;

/// <summary>
/// Настраиваемая часть параметра: экспертное значение ve из сопряжения P_C и критерий
/// квалиметрической оценки. Остальное (ядро, мера, Eval, правило фиксации) задаётся
/// только описанием двойника.
/// </summary>
/// <param name="ExpertValue">ve; <c>null</c> - не задано.</param>
/// <param name="Criterion">Критерий оценки; <c>null</c> - проверяется только область определения.</param>
public sealed record ParameterSettings(double? ExpertValue, QualityCriterion? Criterion);
