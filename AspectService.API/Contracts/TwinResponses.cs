using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.API.Contracts;

/// <summary>Краткие сведения о двойнике.</summary>
/// <param name="Id">Идентификатор двойника (совпадает с идентификатором устройства).</param>
/// <param name="Name">Название.</param>
/// <param name="Status">Квалиметрическая оценка: худший статус среди параметров.</param>
/// <param name="LastUpdate">Время последнего полученного значения.</param>
/// <param name="ParentId">Надсистема, в которую входит двойник.</param>
/// <param name="Subsystems">Подсистемы двойника (P_sub).</param>
public sealed record TwinSummaryResponse(
    string Id,
    string Name,
    QualityStatus Status,
    DateTimeOffset? LastUpdate,
    string? ParentId,
    IReadOnlyList<string> Subsystems);

/// <summary>Двойник: аспекты и параметры с текущим состоянием.</summary>
/// <param name="Status">Худший статус среди параметров и подсистем.</param>
/// <param name="ParentId">Надсистема, в которую входит двойник.</param>
/// <param name="Subsystems">Подсистемы двойника (P_sub).</param>
public sealed record TwinResponse(
    string Id,
    string Name,
    QualityStatus Status,
    DateTimeOffset? LastUpdate,
    string? ParentId,
    IReadOnlyList<string> Subsystems,
    IReadOnlyList<AspectResponse> Aspects);

/// <summary>Аспект P_A(i) и его параметры.</summary>
public sealed record AspectResponse(string Id, string Name, IReadOnlyList<ParameterResponse> Parameters);

/// <summary>Параметр P = ⟨P_Core, P_C, P_t⟩ и его оценка.</summary>
/// <param name="Kind">Primary - значение от датчика, Secondary - вычисляется оператором Eval.</param>
public sealed record ParameterResponse(
    string Id,
    string Name,
    string AspectId,
    ParameterKind Kind,
    CoreResponse Core,
    CouplingResponse Coupling,
    TemporalResponse Temporal,
    ParameterQualityResponse Quality);

/// <summary>Ядро параметра P_Core.</summary>
/// <param name="Min">vmin.</param>
/// <param name="Max">vmax.</param>
/// <param name="Init">Значение по умолчанию.</param>
/// <param name="Dimension">Размерность.</param>
public sealed record CoreResponse(ParameterType Type, double Min, double Max, double Init, string Dimension);

/// <summary>Сопряжение параметра P_C = ⟨ve, vm, Δ, M, C⟩.</summary>
/// <param name="Expert">ve - экспертное значение.</param>
/// <param name="Measured">vm - измеренное или вычисленное значение.</param>
/// <param name="Residual">Δ - невязка.</param>
/// <param name="ResidualUnit">Единица невязки: размерность параметра или «%».</param>
/// <param name="Measure">M - мера невязки: absolute или relative.</param>
/// <param name="Operator">C - оператор сопряжения: sensor или eval.</param>
/// <param name="Expression">Формула Eval для вторичного параметра.</param>
/// <param name="Inputs">Входные параметры Eval.</param>
/// <param name="Source">Точка данных устройства, от которой приходит vm первичного параметра; null - не привязан.</param>
public sealed record CouplingResponse(
    double? Expert,
    double? Measured,
    double? Residual,
    string ResidualUnit,
    string Measure,
    string Operator,
    string? Expression,
    IReadOnlyList<string> Inputs,
    SourceResponse? Source = null);

/// <summary>Привязка параметра к точке данных устройства (тегу).</summary>
/// <param name="Protocol">Драйвер протокола: mqtt или modbus.</param>
/// <param name="Address">Адрес в схеме адресации протокола: номер регистра Modbus или топик MQTT.</param>
/// <param name="Device">Подключение; null - подключение с идентификатором двойника.</param>
/// <param name="Access">Read - только чтение, ReadWrite - чтение и запись.</param>
/// <param name="Format">Представление значения в точке данных; null - представление протокола по умолчанию (для modbus - float32).</param>
/// <param name="Scale">Масштаб: значение параметра = значение точки данных × масштаб.</param>
public sealed record SourceResponse(string Protocol, string Address, string? Device, DataAccess Access, string? Format = null, double Scale = 1)
{
    public static SourceResponse From(DataSource source) =>
        new(source.Protocol, source.Address, source.Device, source.Access, source.Format, source.Scale);
}

/// <summary>Команда, переданная устройству.</summary>
/// <param name="Value">Переданное значение. Устройство подтвердит его следующим измерением параметра.</param>
/// <param name="Source">Точка данных, в которую записано значение.</param>
/// <param name="SentAt">Время передачи.</param>
public sealed record CommandResponse(string TwinId, string ParameterId, double Value, SourceResponse Source, DateTimeOffset SentAt);

/// <summary>Темпоральная часть параметра P_t.</summary>
/// <param name="Current">V_temp - текущее значение.</param>
/// <param name="HistoryCount">Количество зафиксированных значений.</param>
/// <param name="FixationInterval">Интервал таймера фиксации.</param>
/// <param name="FixationDeltaMin">Δ_min - минимальное изменение, которое фиксируется.</param>
public sealed record TemporalResponse(
    SampleResponse? Current,
    int HistoryCount,
    TimeSpan? FixationInterval,
    double? FixationDeltaMin);

/// <summary>Значение параметра в момент времени.</summary>
public sealed record SampleResponse(DateTimeOffset Timestamp, double Value);

/// <summary>Квалиметрическая оценка параметра.</summary>
/// <param name="Reason">Пояснение, по какому правилу получен статус.</param>
/// <param name="Criterion">Пороги оценки; null - проверяется только область определения.</param>
public sealed record ParameterQualityResponse(QualityStatus Status, string Reason, CriterionResponse? Criterion);

/// <summary>Критерий оценки: пороги в единицах невязки.</summary>
public sealed record CriterionResponse(double Warning, double Critical, ThresholdDirection Direction);

/// <summary>Квалиметрическая оценка двойника.</summary>
/// <param name="Status">Худший статус среди параметров и подсистем.</param>
/// <param name="Subsystems">Оценки подсистем.</param>
public sealed record TwinQualityResponse(
    string TwinId,
    QualityStatus Status,
    IReadOnlyList<ParameterQualitySummary> Parameters,
    IReadOnlyList<SubsystemQualitySummary> Subsystems);

/// <summary>Оценка подсистемы в сводке.</summary>
public sealed record SubsystemQualitySummary(string TwinId, QualityStatus Status);

/// <summary>Оценка одного параметра в сводке.</summary>
public sealed record ParameterQualitySummary(string ParameterId, QualityStatus Status, double? Residual, string Reason);

/// <summary>История значений параметра ⋃V(t_i).</summary>
public sealed record HistoryResponse(string TwinId, string ParameterId, string Dimension, IReadOnlyList<SampleResponse> Samples);

/// <summary>Значение параметра на заданный момент, восстановленное по истории.</summary>
/// <param name="Value">null, если момент раньше первого известного значения.</param>
public sealed record ValueAtResponse(string TwinId, string ParameterId, DateTimeOffset At, double? Value, string Dimension);
