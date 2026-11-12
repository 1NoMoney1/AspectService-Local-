namespace AspectService.Domain.Model.Coupling;

/// <summary>
/// Оператор сопряжения C, определяющий, откуда берётся значение vm.
/// </summary>
public abstract class CouplingOperator
{
    private protected CouplingOperator()
    {
    }
}

/// <summary>
/// vm поступает от датчика устройства (первичный параметр). Где находится датчик, говорит источник -
/// точка данных устройства, к которой привязан параметр. Без источника параметр остаётся
/// теоретическим: модель работает, но значения в неё не поступают (у реплики подсистемы
/// их передаёт узел-владелец).
/// </summary>
public sealed class SensorCoupling : CouplingOperator
{
    public SensorCoupling(DataSource? source = null)
    {
        Source = source;
    }

    /// <summary>Точка данных устройства; <c>null</c> - параметр не привязан к устройству.</summary>
    public DataSource? Source { get; private set; }

    internal void SetSource(DataSource? source) => Source = source;
}

/// <summary>
/// vm вычисляется оператором Eval по значениям других параметров объекта:
/// P⁽²⁾ = F_Eval(P⁽¹⁾, …) (вторичный параметр).
/// </summary>
public sealed class EvalCoupling : CouplingOperator
{
    private readonly Func<IReadOnlyDictionary<string, double>, double> _formula;

    /// <param name="inputs">Идентификаторы параметров, от которых зависит результат.</param>
    /// <param name="formula">F_Eval: получает значения vm входных параметров по их идентификаторам.</param>
    /// <param name="expression">Текстовая запись формулы для отображения, например <c>√3·U·I·cosφ</c>.</param>
    public EvalCoupling(
        IReadOnlyList<string> inputs,
        Func<IReadOnlyDictionary<string, double>, double> formula,
        string expression)
    {
        if (inputs.Count == 0)
            throw new ArgumentException("Оператор Eval должен иметь хотя бы один входной параметр.", nameof(inputs));
        if (inputs.Distinct().Count() != inputs.Count)
            throw new ArgumentException("Входные параметры оператора Eval повторяются.", nameof(inputs));

        Inputs = inputs;
        _formula = formula;
        Expression = expression;
    }

    public IReadOnlyList<string> Inputs { get; }

    public string Expression { get; }

    public double Evaluate(IReadOnlyDictionary<string, double> inputs) => _formula(inputs);
}
