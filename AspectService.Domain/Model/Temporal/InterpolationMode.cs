namespace AspectService.Domain.Model.Temporal;

public enum InterpolationMode
{
    /// <summary>Линейная интерполяция между соседними значениями.</summary>
    Linear,

    /// <summary>Ступенчатая: действует последнее значение до заданного момента.</summary>
    Step,
}
