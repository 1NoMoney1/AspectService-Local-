using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Domain.Model;

/// <summary>
/// Комплексная модель объекта (рис. 1 статьи): параметрическая модель и квалиметрическая
/// модель, оценивающая её состояние.
/// </summary>
/// <remarks>Класс не потокобезопасен: синхронизацию обеспечивает вызывающий код.</remarks>
public sealed class ComplexModel
{
    public ComplexModel(TwinObject parametric, QualimetricModel qualimetric)
    {
        var unknown = qualimetric.Criteria.Keys
            .Where(id => !parametric.TryGetParameter(id, out _))
            .ToList();
        if (unknown.Count > 0)
            throw new ArgumentException(
                $"Критерии оценки заданы для отсутствующих параметров: {string.Join(", ", unknown)}.",
                nameof(qualimetric));

        Parametric = parametric;
        Qualimetric = qualimetric;
    }

    public string Id => Parametric.Id;

    /// <summary>Параметрическая модель.</summary>
    public TwinObject Parametric { get; }

    /// <summary>Квалиметрическая модель.</summary>
    public QualimetricModel Qualimetric { get; }

    /// <summary>Квалиметрическая оценка текущего состояния.</summary>
    public TwinQuality Evaluate() => Qualimetric.Evaluate(Parametric);

    /// <summary>Задаёт или заменяет критерий оценки параметра.</summary>
    /// <exception cref="KeyNotFoundException">Параметр не найден.</exception>
    public void SetCriterion(QualityCriterion criterion)
    {
        Parametric.GetParameter(criterion.ParameterId);
        Qualimetric.SetCriterion(criterion);
    }

    /// <summary>Удаляет критерий: параметр будет проверяться только на область определения.</summary>
    /// <returns><c>false</c>, если критерия не было.</returns>
    /// <exception cref="KeyNotFoundException">Параметр не найден.</exception>
    public bool RemoveCriterion(string parameterId)
    {
        Parametric.GetParameter(parameterId);
        return Qualimetric.RemoveCriterion(parameterId);
    }
}
