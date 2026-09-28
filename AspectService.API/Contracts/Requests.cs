using System.ComponentModel.DataAnnotations;
using AspectService.Domain.Model.Qualimetry;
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
