using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Infrastructure.Configuration;

// Формат JSON-файла с описанием двойника (пример: AspectService.API/Twins/pump-01.json).
// Все поля допускают null, чтобы загрузчик мог сообщить, какого именно поля не хватает.
// Описание параметра открыто: в том же формате параметр добавляется через REST API.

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

/// <summary>Параметр в описании двойника.</summary>
public sealed class ParameterDocument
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

    /// <summary>
    /// Точка данных устройства, от которой приходит значение первичного параметра; необязательна:
    /// параметр без источника остаётся теоретическим.
    /// </summary>
    public SourceDocument? Source { get; set; }
}

/// <summary>Правило фиксации значений в истории.</summary>
public sealed class FixationDocument
{
    /// <summary>Интервал таймера в формате <c>hh:mm:ss</c>.</summary>
    public TimeSpan? Interval { get; set; }

    public double? DeltaMin { get; set; }
}

/// <summary>Критерий квалиметрической оценки.</summary>
public sealed class QualityDocument
{
    public double? Warning { get; set; }

    public double? Critical { get; set; }

    public ThresholdDirection Direction { get; set; } = ThresholdDirection.Both;
}

/// <summary>
/// Привязка параметра к точке данных устройства (тегу): протокол, подключение, адрес и доступ.
/// Адрес записан в схеме адресации протокола: для <c>modbus</c> - номер первого holding-регистра значения,
/// для <c>mqtt</c> - топик.
/// </summary>
public sealed class SourceDocument
{
    /// <summary>Драйвер протокола: <c>mqtt</c> или <c>modbus</c>.</summary>
    public string? Protocol { get; set; }

    /// <summary>Адрес точки данных в схеме адресации протокола.</summary>
    public string? Address { get; set; }

    /// <summary>Подключение (для Modbus - сервер из <c>Modbus:Devices</c>); по умолчанию - двойник.</summary>
    public string? Device { get; set; }

    /// <summary><c>read</c> - только чтение, <c>readWrite</c> - модель может передавать устройству новое значение.</summary>
    public DataAccess Access { get; set; } = DataAccess.Read;

    /// <summary>
    /// Представление значения в точке данных. Для <c>modbus</c>: <c>float32</c> (по умолчанию, два регистра),
    /// <c>int16</c>, <c>uint16</c> (один регистр), <c>int32</c>, <c>uint32</c> (два регистра). Для <c>mqtt</c> не задаётся.
    /// </summary>
    public string? Format { get; set; }

    /// <summary>Масштаб: значение параметра = значение точки данных × масштаб; по умолчанию 1.</summary>
    public double? Scale { get; set; }

    public static SourceDocument From(DataSource source) => new()
    {
        Protocol = source.Protocol,
        Address = source.Address,
        Device = source.Device,
        Access = source.Access,
        Format = source.Format,
        Scale = source.Scale == 1 ? null : source.Scale,
    };

    /// <exception cref="ArgumentException">Не задан протокол или адрес либо масштаб некорректен.</exception>
    public DataSource ToSource() =>
        new(Protocol ?? throw new ArgumentException("не задано поле source.protocol."),
            Address ?? throw new ArgumentException("не задано поле source.address."),
            Device,
            Access,
            Format,
            Scale ?? 1);
}

/// <summary>Параметр, добавляемый к двойнику во время работы: аспект и описание в формате файла двойника.</summary>
public sealed record ParameterDefinition(string AspectId, ParameterDocument Parameter);
