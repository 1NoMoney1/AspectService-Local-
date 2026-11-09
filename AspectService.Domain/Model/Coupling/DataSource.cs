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
    public DataSource(string protocol, string address, string? device = null, DataAccess access = DataAccess.Read)
    {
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
    }

    public string Protocol { get; }

    public string Address { get; }

    public string? Device { get; }

    public DataAccess Access { get; }

    /// <summary>Можно ли передать в точку данных новое значение.</summary>
    public bool Writable => Access == DataAccess.ReadWrite;

    public override string ToString() =>
        $"{Protocol}:{(Device is null ? "" : Device + "/")}{Address}{(Writable ? " (чтение и запись)" : "")}";
}
