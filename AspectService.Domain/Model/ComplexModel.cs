using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Domain.Model;

/// <summary>
/// Комплексная модель объекта (рис. 1 статьи): параметрическая модель и квалиметрическая
/// модель, оценивающая её состояние.
/// </summary>
/// <remarks>Класс не потокобезопасен: синхронизацию обеспечивает вызывающий код.</remarks>
public sealed class ComplexModel
{
    private readonly List<ComplexModel> _subsystems;

    /// <param name="subsystems">
    /// Комплексные модели подсистем; их параметрические модели должны быть подсистемами
    /// <paramref name="parametric"/> (<see cref="TwinObject.AddChild"/>).
    /// </param>
    public ComplexModel(TwinObject parametric, QualimetricModel qualimetric, IEnumerable<ComplexModel>? subsystems = null)
    {
        _subsystems = subsystems?.ToList() ?? [];
        if (_subsystems.Any(s => s.Parametric.Parent != parametric)
            || _subsystems.Count != parametric.Children.Count)
            throw new ArgumentException(
                "Комплексные модели подсистем должны соответствовать подсистемам параметрической модели.",
                nameof(subsystems));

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

    /// <summary>Комплексные модели подсистем.</summary>
    public IReadOnlyList<ComplexModel> Subsystems => _subsystems;

    /// <summary>
    /// Квалиметрическая оценка текущего состояния: объект в целом оценивается по худшему
    /// статусу среди своих параметров и подсистем.
    /// </summary>
    /// <param name="freshness">Проверка актуальности данных; <c>null</c> - возраст данных не учитывается.</param>
    public TwinQuality Evaluate(Freshness? freshness = null)
    {
        var own = Qualimetric.Evaluate(Parametric, freshness);
        if (_subsystems.Count == 0)
            return own;

        var subsystems = _subsystems.Select(s => s.Evaluate(freshness)).ToList();
        var statuses = subsystems.Select(s => s.Status);
        if (own.Parameters.Count > 0)
            statuses = statuses.Append(own.Status);

        return own with { Status = statuses.Max(), Subsystems = subsystems };
    }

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

    /// <summary>Добавляет параметр в аспект вместе с критерием оценки. Если проверка не пройдена, модель не меняется.</summary>
    /// <exception cref="KeyNotFoundException">Аспект не найден.</exception>
    /// <exception cref="ArgumentException">Параметр уже есть, нет входов Eval, ve вне области определения или критерий относится к другому параметру.</exception>
    public Parameter AddParameter(string aspectId, Parameter parameter, double? expertValue, QualityCriterion? criterion)
    {
        if (criterion is not null && criterion.ParameterId != parameter.Id)
            throw new ArgumentException(
                $"Критерий относится к параметру «{criterion.ParameterId}», а не «{parameter.Id}».", nameof(criterion));

        Parametric.AddParameter(aspectId, parameter, expertValue);
        if (criterion is not null)
            Qualimetric.SetCriterion(criterion);
        return parameter;
    }

    /// <summary>Удаляет параметр и его критерий оценки.</summary>
    /// <exception cref="KeyNotFoundException">Параметр не найден.</exception>
    /// <exception cref="InvalidOperationException">От параметра зависят формулы Eval.</exception>
    public Parameter RemoveParameter(string parameterId)
    {
        var parameter = Parametric.RemoveParameter(parameterId);
        Qualimetric.RemoveCriterion(parameterId);
        return parameter;
    }

    /// <summary>Текущие экспертное значение и критерий оценки параметра.</summary>
    /// <exception cref="KeyNotFoundException">Параметр не найден.</exception>
    public ParameterSettings GetSettings(string parameterId)
    {
        var parameter = Parametric.GetParameter(parameterId);
        Qualimetric.Criteria.TryGetValue(parameterId, out var criterion);
        return new ParameterSettings(parameter.Coupling.ExpertValue, criterion);
    }

    /// <summary>
    /// Задаёт экспертное значение и критерий оценки параметра. Если настройки не проходят
    /// проверку, модель не меняется.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Параметр не найден.</exception>
    /// <exception cref="ArgumentException">ve вне области определения или критерий относится к другому параметру.</exception>
    public void ApplySettings(string parameterId, ParameterSettings settings)
    {
        Parametric.GetParameter(parameterId);
        if (settings.Criterion is { } criterion && criterion.ParameterId != parameterId)
            throw new ArgumentException(
                $"Критерий относится к параметру «{criterion.ParameterId}», а не «{parameterId}».", nameof(settings));

        // ve проверяется первым: если оно не подходит, критерий ещё не изменён.
        Parametric.SetExpertValue(parameterId, settings.ExpertValue);
        if (settings.Criterion is { } replacement)
            Qualimetric.SetCriterion(replacement);
        else
            Qualimetric.RemoveCriterion(parameterId);
    }
}
