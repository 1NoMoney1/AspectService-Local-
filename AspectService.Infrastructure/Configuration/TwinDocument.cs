using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Infrastructure.Configuration;

// Формат JSON-файла с описанием двойника (пример: AspectService.API/Twins/pump-01.json).
// Все поля допускают null, чтобы загрузчик мог сообщить, какого именно поля не хватает.

internal sealed class TwinDocument
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    /// <summary>Идентификаторы двойников-подсистем (P_sub), описанных в других файлах.</summary>
    public List<string>? Subsystems { get; set; }

    public List<AspectDocument>? Aspects { get; set; }
}

internal sealed class AspectDocument
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public List<ParameterDocument>? Parameters { get; set; }
}

internal sealed class ParameterDocument
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public ParameterType Type { get; set; } = ParameterType.Real;

    public double? Min { get; set; }

    public double? Max { get; set; }

    /// <summary>По умолчанию - 0, если он входит в [min; max], иначе min.</summary>
    public double? Init { get; set; }

    public string? Dimension { get; set; }

    /// <summary>Экспертное значение ve.</summary>
    public double? Expert { get; set; }

    /// <summary>Мера невязки: <c>absolute</c> или <c>relative</c>.</summary>
    public string? Measure { get; set; }

    public FixationDocument? Fixation { get; set; }

    /// <summary>Формула Eval; если задана, параметр вторичный.</summary>
    public string? Eval { get; set; }

    /// <summary>Критерий квалиметрической оценки; необязателен.</summary>
    public QualityDocument? Quality { get; set; }
}

internal sealed class FixationDocument
{
    /// <summary>Интервал таймера в формате <c>hh:mm:ss</c>.</summary>
    public TimeSpan? Interval { get; set; }

    public double? DeltaMin { get; set; }
}

internal sealed class QualityDocument
{
    public double? Warning { get; set; }

    public double? Critical { get; set; }

    public ThresholdDirection Direction { get; set; } = ThresholdDirection.Both;
}
