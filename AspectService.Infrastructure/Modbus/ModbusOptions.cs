namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Подключения к устройствам Modbus TCP (секция <c>Modbus</c>). Какие регистры читать, задают привязки
/// параметров в описаниях двойников (<c>"source": { "protocol": "modbus", "device": ..., "address": ... }</c>),
/// как в SCADA: каналы и устройства настраиваются отдельно от тегов.
/// </summary>
public sealed class ModbusOptions
{
    public const string Section = "Modbus";

    public List<ModbusDeviceOptions> Devices { get; set; } = [];
}

/// <summary>Подключение к устройству Modbus TCP.</summary>
public sealed class ModbusDeviceOptions
{
    /// <summary>Имя подключения: на него ссылается поле <c>device</c> в привязке параметра (по умолчанию - двойник).</summary>
    public string DeviceId { get; set; } = "";

    /// <summary>Постоянный DID устройства. Старые привязки могут использовать DeviceId.</summary>
    public string? Did { get; set; }

    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 502;

    /// <summary>Адрес устройства (unit id).</summary>
    public byte UnitId { get; set; } = 1;

    /// <summary>Период опроса.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Наибольшее время ожидания подключения и ответа.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Пауза перед повторным подключением после ошибки.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);
}
