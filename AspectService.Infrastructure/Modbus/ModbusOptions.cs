namespace AspectService.Infrastructure.Modbus;

/// <summary>Устройства, опрашиваемые по Modbus TCP (секция <c>Modbus</c>).</summary>
public sealed class ModbusOptions
{
    public const string Section = "Modbus";

    public List<ModbusDeviceOptions> Devices { get; set; } = [];
}

/// <summary>Устройство Modbus TCP и карта его регистров.</summary>
public sealed class ModbusDeviceOptions
{
    /// <summary>Идентификатор устройства; совпадает с идентификатором двойника.</summary>
    public string DeviceId { get; set; } = "";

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

    /// <summary>Регистры с вещественными значениями параметров (float32, два регистра на значение).</summary>
    public List<ModbusRegisterOptions> Registers { get; set; } = [];
}

/// <summary>Параметр двойника, значение которого хранится в паре регистров.</summary>
public sealed class ModbusRegisterOptions
{
    /// <summary>Адрес первого из двух holding-регистров (с нуля).</summary>
    public ushort Address { get; set; }

    public string AspectId { get; set; } = "";

    public string ParameterId { get; set; } = "";
}
