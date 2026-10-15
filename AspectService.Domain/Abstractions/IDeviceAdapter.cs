namespace AspectService.Domain.Abstractions;

/// <summary>Измерение первичного параметра, полученное от устройства.</summary>
public readonly record struct DeviceReading(
    string DeviceId,
    string AspectId,
    string ParameterId,
    double Value,
    DateTimeOffset Timestamp);

/// <summary>
/// Адаптер протокола связи с устройствами (MQTT, OPC UA, Modbus и т. д.).
/// </summary>
public interface IDeviceAdapter
{
    /// <summary>Название протокола.</summary>
    string Protocol { get; }

    /// <summary>
    /// Поток измерений от устройств. Подключение устанавливается в начале перечисления,
    /// восстанавливается при обрыве и закрывается при отмене.
    /// </summary>
    IAsyncEnumerable<DeviceReading> ReadAllAsync(CancellationToken cancellationToken);
}
