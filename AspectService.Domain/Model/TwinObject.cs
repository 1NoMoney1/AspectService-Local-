using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Model;

/// <summary>
/// Объект параметрической модели (цифровой двойник): P = ⋃ P_A(i).
/// Все изменения значений параметров проходят через объект, чтобы после каждого нового
/// измерения пересчитывались зависящие от него вторичные параметры.
/// </summary>
/// <remarks>Класс не потокобезопасен: синхронизацию обеспечивает вызывающий код.</remarks>
public sealed class TwinObject
{
    private readonly List<Aspect> _aspects = new();
    private readonly Dictionary<string, Parameter> _parameters = new();

    // Вторичные параметры в порядке добавления. Входы Eval должны быть добавлены раньше,
    // поэтому такой порядок одновременно является порядком вычисления и исключает циклы.
    private readonly List<Parameter> _secondary = new();

    public TwinObject(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Идентификатор объекта не задан.", nameof(id));

        Id = id;
        Name = name;
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<Aspect> Aspects => _aspects;

    public IEnumerable<Parameter> Parameters => _aspects.SelectMany(a => a.Parameters);

    public Aspect AddAspect(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Идентификатор аспекта не задан.", nameof(id));
        if (_aspects.Any(a => a.Id == id))
            throw new ArgumentException($"Аспект «{id}» уже существует.", nameof(id));

        var aspect = new Aspect(id, name);
        _aspects.Add(aspect);
        return aspect;
    }

    /// <summary>
    /// Добавляет параметр в аспект. Входные параметры оператора Eval должны быть добавлены раньше.
    /// </summary>
    public Parameter AddParameter(string aspectId, Parameter parameter, double? expertValue = null)
    {
        var aspect = _aspects.FirstOrDefault(a => a.Id == aspectId)
            ?? throw new KeyNotFoundException($"Аспект «{aspectId}» не найден.");
        if (_parameters.ContainsKey(parameter.Id))
            throw new ArgumentException($"Параметр «{parameter.Id}» уже существует.", nameof(parameter));

        if (parameter.Coupling.Operator is EvalCoupling eval)
        {
            var missing = eval.Inputs.Where(input => !_parameters.ContainsKey(input)).ToList();
            if (missing.Count > 0)
                throw new ArgumentException(
                    $"Входные параметры Eval для «{parameter.Id}» не найдены: {string.Join(", ", missing)}. " +
                    "Входные параметры должны быть добавлены раньше вычисляемого.",
                    nameof(parameter));
        }

        parameter.SetExpertValue(expertValue);
        aspect.Add(parameter);
        _parameters.Add(parameter.Id, parameter);
        if (parameter.Kind == ParameterKind.Secondary)
            _secondary.Add(parameter);

        return parameter;
    }

    public Parameter GetParameter(string id) =>
        _parameters.TryGetValue(id, out var parameter)
            ? parameter
            : throw new KeyNotFoundException($"Параметр «{id}» не найден.");

    public bool TryGetParameter(string id, out Parameter parameter) =>
        _parameters.TryGetValue(id, out parameter!);

    /// <summary>Задаёт экспертное значение ve (или сбрасывает его, если <paramref name="value"/> равно <c>null</c>).</summary>
    public void SetExpertValue(string parameterId, double? value) =>
        GetParameter(parameterId).SetExpertValue(value);

    /// <summary>
    /// Принимает измерение первичного параметра от датчика и пересчитывает зависящие от него
    /// вторичные параметры.
    /// </summary>
    /// <returns><c>false</c>, если измерение устарело и было проигнорировано.</returns>
    public bool ApplyReading(string parameterId, double value, DateTimeOffset timestamp)
    {
        var parameter = GetParameter(parameterId);
        if (parameter.Kind != ParameterKind.Primary)
            throw new InvalidOperationException(
                $"Параметр «{parameterId}» вторичный: его значение вычисляет оператор Eval.");

        if (!Accept(parameter, value, timestamp))
            return false;

        EvaluateSecondary(parameterId, timestamp);
        return true;
    }

    /// <summary>
    /// Значение зафиксировано в истории параметра (событие E). По нему сохраняется история.
    /// Вызывается синхронно, внутри операции, которая изменила объект.
    /// </summary>
    public event Action<Parameter, ParameterSample>? SampleFixed;

    /// <summary>Срабатывание таймера фиксации для всех параметров объекта.</summary>
    /// <returns>Количество параметров, значения которых зафиксированы.</returns>
    public int Tick(DateTimeOffset now)
    {
        var count = 0;
        foreach (var parameter in Parameters)
        {
            if (!parameter.Temporal.Tick(now))
                continue;

            count++;
            SampleFixed?.Invoke(parameter, parameter.Temporal.History[^1]);
        }

        return count;
    }

    /// <summary>
    /// Загружает сохранённую историю в параметр, у которого ещё нет значений: последнее значение
    /// становится текущим. Событие <see cref="SampleFixed"/> при этом не возникает.
    /// </summary>
    public void RestoreHistory(string parameterId, IReadOnlyList<ParameterSample> history) =>
        GetParameter(parameterId).Restore(history);

    /// <summary>
    /// Удаляет из памяти значения старше <paramref name="cutoff"/>, оставляя у каждого параметра
    /// последнее зафиксированное значение.
    /// </summary>
    /// <returns>Количество удалённых значений.</returns>
    public int TrimHistory(DateTimeOffset cutoff) => Parameters.Sum(p => p.Temporal.TrimBefore(cutoff));

    private bool Accept(Parameter parameter, double value, DateTimeOffset timestamp)
    {
        var acceptance = parameter.Accept(value, timestamp);
        if (acceptance == Acceptance.Fixed)
            SampleFixed?.Invoke(parameter, parameter.Temporal.History[^1]);

        return acceptance != Acceptance.Stale;
    }

    /// <summary>
    /// Оператор Eval: пересчитывает вторичные параметры, которые прямо или через другие
    /// вторичные параметры зависят от изменившегося параметра.
    /// </summary>
    private void EvaluateSecondary(string changedId, DateTimeOffset timestamp)
    {
        var changed = new HashSet<string> { changedId };

        foreach (var parameter in _secondary)
        {
            var eval = (EvalCoupling)parameter.Coupling.Operator;
            if (!eval.Inputs.Any(changed.Contains))
                continue;

            var inputs = new Dictionary<string, double>();
            foreach (var input in eval.Inputs)
            {
                if (_parameters[input].Coupling.MeasuredValue is not { } value)
                    break;
                inputs[input] = value;
            }

            if (inputs.Count != eval.Inputs.Count)
                continue;

            var result = eval.Evaluate(inputs);
            if (!parameter.Core.Conforms(result))
                continue;

            // Входы могли прийти с разными метками времени; вторичный параметр не должен
            // «уходить в прошлое» относительно уже вычисленных значений.
            var at = parameter.Temporal.LastTimestamp is { } last && last > timestamp ? last : timestamp;
            if (Accept(parameter, result, at))
                changed.Add(parameter.Id);
        }
    }
}
