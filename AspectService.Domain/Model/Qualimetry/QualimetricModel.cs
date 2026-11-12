using System.Globalization;

namespace AspectService.Domain.Model.Qualimetry;

/// <summary>
/// Квалиметрическая модель: оценивает качество состояния объекта по невязкам его параметров.
/// </summary>
/// <remarks>
/// Правила для каждого параметра:
/// <list type="number">
/// <item>vm ещё не получено - <see cref="QualityStatus.Unknown"/>;</item>
/// <item>данные устарели (если задана проверка <see cref="Freshness"/>) - <see cref="QualityStatus.Unknown"/>:
/// последнее известное значение нельзя выдавать за текущее состояние объекта;</item>
/// <item>vm вне области определения [vmin; vmax] - <see cref="QualityStatus.Critical"/>;</item>
/// <item>нет критерия - <see cref="QualityStatus.Normal"/> (проверяется только область определения);</item>
/// <item>невязка не определена (нет ve или ve = 0 для относительной меры) - <see cref="QualityStatus.Unknown"/>;</item>
/// <item>иначе статус по порогам критерия.</item>
/// </list>
/// </remarks>
public sealed class QualimetricModel
{
    private readonly Dictionary<string, QualityCriterion> _criteria;

    public QualimetricModel(IEnumerable<QualityCriterion> criteria)
    {
        _criteria = new Dictionary<string, QualityCriterion>();
        foreach (var criterion in criteria)
        {
            if (!_criteria.TryAdd(criterion.ParameterId, criterion))
                throw new ArgumentException($"Критерий для параметра «{criterion.ParameterId}» задан дважды.", nameof(criteria));
        }
    }

    public IReadOnlyDictionary<string, QualityCriterion> Criteria => _criteria;

    // Изменяются через ComplexModel, которая проверяет, что параметр существует.
    internal void SetCriterion(QualityCriterion criterion) => _criteria[criterion.ParameterId] = criterion;

    internal bool RemoveCriterion(string parameterId) => _criteria.Remove(parameterId);

    /// <param name="freshness">Проверка актуальности данных; <c>null</c> - возраст данных не учитывается.</param>
    public TwinQuality Evaluate(TwinObject twin, Freshness? freshness = null)
    {
        var parameters = twin.Parameters.Select(p => Evaluate(twin, p, freshness)).ToList();
        var status = parameters.Count == 0 ? QualityStatus.Unknown : parameters.Max(p => p.Status);
        return new TwinQuality(twin.Id, status, parameters);
    }

    /// <summary>Оценка параметра без учёта возраста данных.</summary>
    public ParameterQuality Evaluate(Parameter parameter) => Evaluate(parameter, null);

    /// <summary>Оценка параметра объекта <paramref name="twin"/> с проверкой актуальности данных.</summary>
    public ParameterQuality Evaluate(TwinObject twin, Parameter parameter, Freshness? freshness) =>
        Evaluate(parameter, freshness is { } f && twin.DataTimestamp(parameter.Id) is { } updated && f.Now - updated > f.StaleAfter
            ? f.Now - updated
            : null);

    /// <param name="staleFor">Сколько времени данные параметра не обновлялись, если это дольше допустимого.</param>
    private ParameterQuality Evaluate(Parameter parameter, TimeSpan? staleFor)
    {
        var core = parameter.Core;
        var residual = parameter.Coupling.Residual;

        if (parameter.Coupling.MeasuredValue is not { } vm)
            return Result(QualityStatus.Unknown, "нет измерений");

        if (staleFor is { } age)
            return Result(QualityStatus.Unknown, Invariant($"данные устарели: нет обновления {Math.Floor(age.TotalSeconds):0} с"));

        if (!core.IsInDomain(vm))
            return Result(QualityStatus.Critical, Invariant($"значение {vm} вне области определения [{core.Min}; {core.Max}]"));

        if (!_criteria.TryGetValue(parameter.Id, out var criterion))
            return Result(QualityStatus.Normal, "критерий не задан, значение в области определения");

        if (residual is not { } delta)
            return Result(QualityStatus.Unknown, "невязка не определена");

        var status = criterion.Classify(delta);
        var unit = parameter.Coupling.Measure.Unit(core);
        var deviation = WithUnit(criterion.Deviation(delta), unit);
        var reason = status switch
        {
            QualityStatus.Critical => $"отклонение {deviation} > критического порога {WithUnit(criterion.Critical, unit)}",
            QualityStatus.Warning => $"отклонение {deviation} > порога предупреждения {WithUnit(criterion.Warning, unit)}",
            _ => $"отклонение {deviation} ≤ порога предупреждения {WithUnit(criterion.Warning, unit)}",
        };
        return Result(status, reason);

        ParameterQuality Result(QualityStatus s, string r) => new(parameter.Id, s, residual, r);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string WithUnit(double value, string unit)
    {
        var number = value.ToString("0.###", CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(unit) ? number : $"{number} {unit}";
    }
}
