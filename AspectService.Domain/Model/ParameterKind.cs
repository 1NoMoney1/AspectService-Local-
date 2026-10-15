namespace AspectService.Domain.Model;

public enum ParameterKind
{
    /// <summary>Первичный параметр P⁽¹⁾: значение vm поступает от датчика.</summary>
    Primary,

    /// <summary>Вторичный параметр P⁽²⁾: значение vm вычисляет оператор Eval.</summary>
    Secondary,
}
