namespace AspectService.Domain.Model.Qualimetry;

/// <summary>
/// Результат квалиметрической оценки. Значения упорядочены по возрастанию тяжести:
/// оценка объекта — наибольшее значение среди его параметров.
/// </summary>
public enum QualityStatus
{
    /// <summary>Невязка в пределах нормы.</summary>
    Normal = 0,

    /// <summary>Оценить нельзя: нет измерений или невязка не определена.</summary>
    Unknown = 1,

    /// <summary>Невязка превысила порог предупреждения.</summary>
    Warning = 2,

    /// <summary>Невязка превысила критический порог или значение вне области определения.</summary>
    Critical = 3,
}
