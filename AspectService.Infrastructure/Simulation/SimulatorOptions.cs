namespace AspectService.Infrastructure.Simulation;

/// <summary>Настройки симулятора двигателя (секция <c>Simulator</c>).</summary>
public sealed class SimulatorOptions
{
    public const string Section = "Simulator";

    /// <summary>Выключается, когда данные публикует реальное устройство.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Идентификатор устройства в топиках; совпадает с идентификатором двойника.</summary>
    public string DeviceId { get; set; } = "pump-01";

    /// <summary>Период опроса датчиков.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Начальное значение генератора шума; задаётся для воспроизводимых запусков.</summary>
    public int? Seed { get; set; }
}
