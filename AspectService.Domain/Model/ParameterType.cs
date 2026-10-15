namespace AspectService.Domain.Model;

/// <summary>
/// Тип параметра (<c>type</c> в ядре P_Core). Значения всех типов хранятся как <see cref="double"/>,
/// тип задаёт допустимое множество значений и способ интерполяции истории.
/// </summary>
public enum ParameterType
{
    /// <summary>Вещественный параметр, история интерполируется линейно.</summary>
    Real,

    /// <summary>Целочисленный параметр, история интерполируется ступенчато.</summary>
    Integer,

    /// <summary>Логический параметр (0 или 1), история интерполируется ступенчато.</summary>
    Boolean,
}
