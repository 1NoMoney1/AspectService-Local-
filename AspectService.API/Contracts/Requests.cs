using System.ComponentModel.DataAnnotations;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Simulation;

namespace AspectService.API.Contracts;

/// <summary>Экспертное значение ve.</summary>
/// <param name="Value">Новое значение; null сбрасывает ve, и невязка становится неопределённой.</param>
public sealed record ExpertValueRequest(double? Value);

/// <summary>Критерий оценки параметра.</summary>
/// <param name="Warning">Порог предупреждения в единицах невязки.</param>
/// <param name="Critical">Критический порог в единицах невязки.</param>
/// <param name="Direction">Both - отклонения в обе стороны, Upper - только превышение, Lower - только занижение.</param>
public sealed record CriterionRequest(
    [Required] double? Warning,
    [Required] double? Critical,
    ThresholdDirection Direction = ThresholdDirection.Both);

/// <summary>Точка данных устройства (тег), к которой привязывается параметр.</summary>
/// <param name="Protocol">Драйвер протокола: mqtt или modbus.</param>
/// <param name="Address">
/// Адрес в схеме адресации протокола: для modbus - номер первого из двух holding-регистров со значением float32
/// или другого формата (например, "8"), для mqtt - топик (например, "aspect/devices/pump-01/mechanical/speed").
/// </param>
/// <param name="Device">Подключение: для modbus - устройство из настроек Modbus:Devices; по умолчанию - двойник.</param>
/// <param name="Access">Read - только чтение, ReadWrite - модель может передавать устройству новое значение.</param>
/// <param name="Format">
/// Представление значения в точке данных. Для modbus: float32 (по умолчанию, два регистра), int16, uint16
/// (один регистр), int32, uint32 (два регистра). Для mqtt не задаётся.
/// </param>
/// <param name="Scale">Масштаб: значение параметра = значение точки данных × масштаб; по умолчанию 1.</param>
public sealed record SourceRequest(
    [Required] string? Protocol,
    [Required] string? Address,
    string? Device = null,
    DataAccess Access = DataAccess.Read,
    string? Format = null,
    double? Scale = null);

/// <summary>Новое значение для точки данных устройства (уставка, команда).</summary>
/// <param name="Value">Значение в единицах параметра; должно входить в его область определения.</param>
public sealed record CommandRequest([Required] double? Value);

/// <summary>Новый параметр двойника.</summary>
/// <param name="AspectId">Аспект, в который добавляется параметр, например thermal.</param>
/// <param name="Parameter">
/// Описание параметра в том же формате, что в файле описания двойника (Twins/*.json): id, name, min, max,
/// dimension, expert, measure, fixation, quality и source - привязка к точке данных устройства.
/// </param>
public sealed record AddParameterRequest([Required] string? AspectId, [Required] ParameterDocument? Parameter);

/// <summary>Неисправность, внедряемая в симулятор.</summary>
public sealed record SimulatorFaultRequest([Required] PumpMotorFault? Fault);

/// <summary>Состояние симулятора.</summary>
/// <param name="DeviceId">Идентификатор устройства; совпадает с идентификатором двойника.</param>
/// <param name="Protocol">Протокол, по которому устройство передаёт данные.</param>
/// <param name="Enabled">Работает ли симулятор.</param>
/// <param name="Fault">Текущая неисправность.</param>
/// <param name="AvailableFaults">Неисправности, которые можно внедрить.</param>
public sealed record SimulatorResponse(
    string DeviceId,
    string Protocol,
    bool Enabled,
    PumpMotorFault Fault,
    IReadOnlyList<PumpMotorFault> AvailableFaults);
