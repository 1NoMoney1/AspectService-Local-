namespace AspectService.Domain.Model;

/// <summary>
/// Ядро параметра P_Core = ⟨name, type, V, vmin, vmax, init, dim⟩.
/// Значение V вынесено в сопряжение (<see cref="Coupling.ParameterCoupling"/>): V.ve и V.vm.
/// </summary>
public sealed record ParameterCore
{
    public ParameterCore(
        string id,
        string name,
        ParameterType type,
        double min,
        double max,
        double init,
        string dimension)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Идентификатор параметра не задан.", nameof(id));
        if (!IsValidId(id))
            throw new ArgumentException(
                $"Идентификатор параметра «{id}» некорректен: допустимы буквы, цифры, «_» и «-», первой - буква или «_», не больше {MaxIdLength} символов.",
                nameof(id));
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max)
            throw new ArgumentException($"Некорректная область определения [{min}; {max}].");

        Id = id;
        Name = name;
        Type = type;
        Min = min;
        Max = max;
        Dimension = dimension;

        if (!Conforms(init) || !IsInDomain(init))
            throw new ArgumentOutOfRangeException(nameof(init), init, "Значение по умолчанию вне области определения.");
        Init = init;
    }

    /// <summary>Наибольшая длина идентификатора.</summary>
    public const int MaxIdLength = 64;

    /// <summary>
    /// Идентификатор входит в имена топиков, файлов истории и адреса REST API, поэтому состоит только из букв,
    /// цифр, «_» и «-» и начинается с буквы или «_».
    /// </summary>
    public static bool IsValidId(string id) =>
        id.Length is > 0 and <= MaxIdLength
        && (char.IsLetter(id[0]) || id[0] == '_')
        && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');

    /// <summary>Машинный идентификатор, уникальный в пределах объекта (например, <c>current</c>).</summary>
    public string Id { get; }

    /// <summary>Имя параметра (например, «Ток фазы»).</summary>
    public string Name { get; }

    public ParameterType Type { get; }

    /// <summary>vmin.</summary>
    public double Min { get; }

    /// <summary>vmax.</summary>
    public double Max { get; }

    /// <summary>init - значение по умолчанию.</summary>
    public double Init { get; }

    /// <summary>dim - размерность (единица измерения).</summary>
    public string Dimension { get; }

    /// <summary>Входит ли значение в область определения [vmin; vmax].</summary>
    public bool IsInDomain(double value) => value >= Min && value <= Max;

    /// <summary>Соответствует ли значение типу параметра (без проверки области определения).</summary>
    public bool Conforms(double value) => Type switch
    {
        ParameterType.Real => double.IsFinite(value),
        ParameterType.Integer => double.IsFinite(value) && Math.Floor(value) == value,
        ParameterType.Boolean => value is 0 or 1,
        _ => false,
    };
}
