using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Model;

/// <summary>
/// Объект параметрической модели (цифровой двойник): P = ⋃ P_A(i).
/// Все изменения значений параметров проходят через объект, чтобы после каждого нового
/// измерения пересчитывались зависящие от него вторичные параметры, в том числе
/// у объектов-родителей (P⁽²⁾ = F_Eval(P⁽¹⁾, P_sub)).
/// </summary>
/// <remarks>
/// Класс не потокобезопасен: синхронизацию обеспечивает вызывающий код, причём одна блокировка
/// должна охватывать всю иерархию, потому что изменение подсистемы меняет и родителя.
/// </remarks>
public sealed class TwinObject
{
    /// <summary>Разделитель в ссылке на параметр подсистемы: <c>pump-01/active_power</c>.</summary>
    public const char SubsystemSeparator = '/';

    private readonly List<Aspect> _aspects = new();
    private readonly Dictionary<string, Parameter> _parameters = new();
    private readonly List<TwinObject> _children = new();

    // Вторичные параметры в порядке добавления. Входы Eval должны быть добавлены раньше,
    // поэтому такой порядок одновременно является порядком вычисления и исключает циклы.
    private readonly List<Parameter> _secondary = new();

    public TwinObject(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Идентификатор объекта не задан.", nameof(id));
        if (id.Contains(SubsystemSeparator))
            throw new ArgumentException($"Идентификатор объекта «{id}» не может содержать «{SubsystemSeparator}».", nameof(id));

        Id = id;
        Name = name;
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<Aspect> Aspects => _aspects;

    public IEnumerable<Parameter> Parameters => _aspects.SelectMany(a => a.Parameters);

    /// <summary>Объект-родитель (надсистема); <c>null</c> для корня иерархии.</summary>
    public TwinObject? Parent { get; private set; }

    /// <summary>Подсистемы (дочерние объекты).</summary>
    public IReadOnlyList<TwinObject> Children => _children;

    /// <summary>Корень иерархии, в которую входит объект.</summary>
    public TwinObject Root => Parent?.Root ?? this;

    /// <summary>
    /// Добавляет подсистему. Подсистемы добавляются до параметров, которые на них ссылаются.
    /// </summary>
    public void AddChild(TwinObject child)
    {
        if (child.Parent is not null)
            throw new ArgumentException($"Объект «{child.Id}» уже входит в «{child.Parent.Id}».", nameof(child));
        for (var ancestor = this; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor == child)
                throw new ArgumentException($"Объект «{child.Id}» не может быть подсистемой самого себя.", nameof(child));
        }
        if (_children.Any(c => c.Id == child.Id))
            throw new ArgumentException($"Подсистема «{child.Id}» уже добавлена.", nameof(child));

        _children.Add(child);
        child.Parent = this;
    }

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
        if (parameter.Id.Contains(SubsystemSeparator))
            throw new ArgumentException($"Идентификатор параметра «{parameter.Id}» не может содержать «{SubsystemSeparator}».", nameof(parameter));

        if (parameter.Coupling.Operator is EvalCoupling eval)
        {
            var missing = eval.Inputs.Where(input => FindInput(input) is null).ToList();
            if (missing.Count > 0)
                throw new ArgumentException(
                    $"Входные параметры Eval для «{parameter.Id}» не найдены: {string.Join(", ", missing)}. " +
                    "Входные параметры и подсистемы должны быть добавлены раньше вычисляемого параметра.",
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

    /// <summary>
    /// Момент, на который актуальны данные параметра: для первичного - время последнего измерения,
    /// для вторичного - самое раннее из времён его входов (в том числе параметров подсистем). Вторичный
    /// параметр пересчитывается при изменении любого входа, поэтому свежее вычисление ещё не значит,
    /// что свежи все данные, по которым оно сделано.
    /// </summary>
    /// <returns><c>null</c>, если значения ещё нет.</returns>
    public DateTimeOffset? DataTimestamp(string parameterId)
    {
        var parameter = GetParameter(parameterId);
        if (parameter.Coupling.Operator is not EvalCoupling eval)
            return parameter.Temporal.Current?.Timestamp;
        if (parameter.Temporal.Current is null)
            return null;

        DateTimeOffset? oldest = null;
        foreach (var input in eval.Inputs)
        {
            var separator = input.IndexOf(SubsystemSeparator);
            var owner = separator < 0 ? this : _children.First(c => c.Id == input[..separator]);
            if (owner.DataTimestamp(input[(separator + 1)..]) is not { } updated)
                return null;
            if (oldest is null || updated < oldest)
                oldest = updated;
        }

        return oldest;
    }

    /// <summary>
    /// Удаляет параметр. Параметр, от которого зависят формулы Eval этого объекта или его надсистемы,
    /// удалить нельзя: сначала нужно удалить зависящие от него параметры.
    /// </summary>
    /// <returns>Удалённый параметр.</returns>
    /// <exception cref="InvalidOperationException">От параметра зависят формулы Eval.</exception>
    public Parameter RemoveParameter(string parameterId)
    {
        var parameter = GetParameter(parameterId);
        var dependants = Dependants(this, parameterId)
            .Concat(Parent is { } parent ? Dependants(parent, $"{Id}{SubsystemSeparator}{parameterId}").Select(id => $"{parent.Id}{SubsystemSeparator}{id}") : [])
            .ToList();
        if (dependants.Count > 0)
            throw new InvalidOperationException(
                $"Параметр «{parameterId}» нельзя удалить: от него зависят формулы Eval параметров {string.Join(", ", dependants)}.");

        _aspects.First(a => a.Parameters.Contains(parameter)).Remove(parameter);
        _parameters.Remove(parameterId);
        _secondary.Remove(parameter);
        return parameter;

        static IEnumerable<string> Dependants(TwinObject owner, string input) =>
            owner._secondary.Where(p => ((EvalCoupling)p.Coupling.Operator).Inputs.Contains(input)).Select(p => p.Id);
    }

    /// <summary>Задаёт экспертное значение ve (или сбрасывает его, если <paramref name="value"/> равно <c>null</c>).</summary>
    public void SetExpertValue(string parameterId, double? value) =>
        GetParameter(parameterId).SetExpertValue(value);

    /// <summary>
    /// Привязывает первичный параметр к точке данных устройства или снимает привязку (<paramref name="source"/> = <c>null</c>).
    /// </summary>
    /// <exception cref="InvalidOperationException">Параметр вторичный: его значение вычисляет Eval.</exception>
    public void SetSource(string parameterId, DataSource? source) =>
        GetParameter(parameterId).SetSource(source);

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

        Propagate([parameterId], timestamp);
        return true;
    }

    /// <summary>
    /// Значение зафиксировано в истории параметра (событие E). По нему сохраняется история.
    /// Вызывается синхронно, внутри операции, которая изменила объект.
    /// </summary>
    public event Action<Parameter, ParameterSample>? SampleFixed;

    /// <summary>
    /// Параметр принял новое значение vm: измеренное или вычисленное оператором Eval. Возникает
    /// при каждом принятом значении, а не только при фиксации; по нему узел публикует состояние двойника.
    /// Вызывается синхронно, внутри операции, которая изменила объект.
    /// </summary>
    public event Action<Parameter, ParameterSample>? ValueAccepted;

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
        if (acceptance == Acceptance.Stale)
            return false;

        if (acceptance == Acceptance.Fixed)
            SampleFixed?.Invoke(parameter, parameter.Temporal.History[^1]);
        ValueAccepted?.Invoke(parameter, new ParameterSample(timestamp, value));
        return true;
    }

    /// <summary>
    /// Пересчитывает вторичные параметры объекта, зависящие от изменившихся, и передаёт
    /// изменения родителю, у которого могут быть параметры, вычисляемые по подсистемам.
    /// </summary>
    /// <param name="changed">Изменившиеся параметры: свои (<c>current</c>) или подсистем (<c>pump-01/current</c>).</param>
    private void Propagate(IEnumerable<string> changed, DateTimeOffset timestamp)
    {
        var changedHere = EvaluateSecondary(changed, timestamp);
        Parent?.Propagate(changedHere.Select(id => $"{Id}{SubsystemSeparator}{id}"), timestamp);
    }

    /// <summary>
    /// Оператор Eval: пересчитывает вторичные параметры, которые прямо или через другие
    /// вторичные параметры зависят от изменившихся.
    /// </summary>
    /// <returns>Свои параметры, значение которых изменилось, включая исходные.</returns>
    private List<string> EvaluateSecondary(IEnumerable<string> changedInputs, DateTimeOffset timestamp)
    {
        var changed = new HashSet<string>(changedInputs);
        var changedHere = changed.Where(id => !id.Contains(SubsystemSeparator)).ToList();

        foreach (var parameter in _secondary)
        {
            var eval = (EvalCoupling)parameter.Coupling.Operator;
            if (!eval.Inputs.Any(changed.Contains))
                continue;

            var inputs = new Dictionary<string, double>();
            foreach (var input in eval.Inputs)
            {
                if (FindInput(input)!.Coupling.MeasuredValue is not { } value)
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
            {
                changed.Add(parameter.Id);
                changedHere.Add(parameter.Id);
            }
        }

        return changedHere;
    }

    /// <summary>Параметр по ссылке входа Eval: свой (<c>current</c>) или подсистемы (<c>pump-01/current</c>).</summary>
    private Parameter? FindInput(string reference)
    {
        var separator = reference.IndexOf(SubsystemSeparator);
        if (separator < 0)
            return _parameters.GetValueOrDefault(reference);

        var childId = reference[..separator];
        var parameterId = reference[(separator + 1)..];
        return _children.FirstOrDefault(c => c.Id == childId) is { } child && child.TryGetParameter(parameterId, out var parameter)
            ? parameter
            : null;
    }
}
