namespace AspectService.Domain.Model.Coupling;

/// <summary>Доступ к точке данных устройства.</summary>
public enum DataAccess
{
    /// <summary>Только чтение: значение приходит от устройства.</summary>
    Read,

    /// <summary>Чтение и запись: модель может передать устройству новое значение (уставку, команду).</summary>
    ReadWrite,
}

/// <summary>
/// Источник значения первичного параметра - точка данных (тег) устройства, к которой привязан параметр.
/// Модель от протокола не зависит: адрес записан в схеме адресации драйвера протокола и разбирается
/// только этим драйвером (номер регистра Modbus, топик MQTT, NodeId OPC UA и т. д.).
/// </summary>
public sealed record DataSource
{
    /// <param name="protocol">Драйвер протокола: <c>mqtt</c>, <c>modbus</c> и т. д.</param>
    /// <param name="address">Адрес точки данных в схеме адресации протокола.</param>
    /// <param name="device">
    /// Подключение, через которое доступна точка, если протоколу оно нужно (для Modbus - сервер из
    /// настроек <c>Modbus:Devices</c>); <c>null</c> - подключение с идентификатором двойника.
    /// </param>
    /// <param name="access">Только чтение или чтение и запись.</param>
    /// <param name="format">
    /// Представление значения в точке данных, если протокол их различает (для Modbus - <c>float32</c>,
    /// <c>int16</c>, <c>uint16</c>, <c>int32</c>, <c>uint32</c>); <c>null</c> - представление протокола по умолчанию.
    /// </param>
    /// <param name="scale">
    /// Масштаб: значение параметра = значение точки данных × масштаб (например, 0,1 для температуры,
    /// которую устройство передаёт в десятых долях градуса).
    /// </param>
    public DataSource(
        string protocol,
        string address,
        string? device = null,
        DataAccess access = DataAccess.Read,
        string? format = null,
        double scale = 1)
    {
        if (!double.IsFinite(scale) || scale == 0)
            throw new ArgumentException($"Масштаб источника должен быть конечным числом, отличным от нуля, а не {scale}.", nameof(scale));

        if (string.IsNullOrWhiteSpace(protocol))
            throw new ArgumentException("Протокол источника не задан.", nameof(protocol));
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("Адрес точки данных не задан.", nameof(address));
        if (!Enum.IsDefined(access))
            throw new ArgumentException($"Неизвестный вид доступа {access}.", nameof(access));

        Protocol = protocol.Trim().ToLowerInvariant();
        Address = address.Trim();
        Device = string.IsNullOrWhiteSpace(device) ? null : device.Trim();
        Access = access;
        Format = string.IsNullOrWhiteSpace(format) ? null : format.Trim().ToLowerInvariant();
        Scale = scale;
    }

    public string Protocol { get; }

    public string Address { get; }

    public string? Device { get; }

    public DataAccess Access { get; }

    public string? Format { get; }

    public double Scale { get; }

    /// <summary>Можно ли передать в точку данных новое значение.</summary>
    public bool Writable => Access == DataAccess.ReadWrite;

    public override string ToString() =>
        $"{Protocol}:{(Device is null ? "" : Device + "/")}{Address}{(Format is null ? "" : " " + Format)}{(Writable ? " (чтение и запись)" : "")}";
}
