using AspectService.Domain.Model.Coupling;

namespace AspectService.Domain.Abstractions;

/// <summary>Измерение первичного параметра, полученное от устройства.</summary>
/// <param name="DeviceId">Двойник, которому адресовано измерение: по привязке параметра к точке данных.</param>
public readonly record struct DeviceReading(
    string DeviceId,
    string AspectId,
    string ParameterId,
    double Value,
    DateTimeOffset Timestamp);

/// <summary>
/// Команда устройству: записать новое значение в точку данных, к которой привязан параметр.
/// Это обратное направление информационной связи двойника с объектом: модель → устройство.
/// </summary>
public readonly record struct DeviceCommand(
    string TwinId,
    string AspectId,
    string ParameterId,
    DataSource Source,
    double Value);

/// <summary>
/// Адаптер (драйвер) протокола связи с устройствами (MQTT, OPC UA, Modbus и т. д.). Какие точки данных
/// читать и куда передавать команды, адаптер узнаёт из привязок параметров к источникам.
/// </summary>
public interface IDeviceAdapter
{
    /// <summary>Название протокола.</summary>
    string Protocol { get; }

    /// <summary>Обслуживает ли адаптер точку данных: принимает её значения и передаёт ей команды.</summary>
    bool Serves(DataSource source);

    /// <summary>
    /// Проверяет привязку параметра двойника <paramref name="twinId"/> к точке данных перед тем, как её принять:
    /// настроено ли подключение и, если устройство на связи, существует ли точка. Если устройство недоступно,
    /// привязка принимается: её можно настроить заранее.
    /// </summary>
    /// <exception cref="DataSourceException">Точка данных недостижима: подключение не настроено или устройство её не отдаёт.</exception>
    Task CheckAsync(string twinId, DataSource source, CancellationToken cancellationToken);

    /// <summary>
    /// Поток измерений от устройств. Подключение устанавливается в начале перечисления,
    /// восстанавливается при обрыве и закрывается при отмене.
    /// </summary>
    IAsyncEnumerable<DeviceReading> ReadAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Передаёт устройству новое значение. Команда передаётся по тому же подключению, что и измерения,
    /// поэтому работает, пока идёт перечисление <see cref="ReadAllAsync"/>.
    /// </summary>
    /// <exception cref="DeviceCommandException">Команду не удалось передать или устройство её отклонило.</exception>
    Task WriteAsync(DeviceCommand command, CancellationToken cancellationToken);
}

/// <summary>Команду не удалось передать устройству.</summary>
public sealed class DeviceCommandException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Привязка ведёт к точке данных, которой нет: подключение не настроено или устройство её не отдаёт.</summary>
public sealed class DataSourceException(string message, Exception? innerException = null) : Exception(message, innerException);
