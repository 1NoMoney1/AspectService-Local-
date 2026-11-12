namespace AspectService.Infrastructure.Simulation;

/// <summary>
/// Карта holding-регистров контроллера двигателя, работающего по Modbus TCP. Каждое значение
/// занимает два регистра (float32, старшее слово первым). Такую таблицу обычно приводят
/// в документации устройства; по ней в описании двойника (Twins/pump-02.json) заданы привязки
/// параметров: <c>"source": { "protocol": "modbus", "device": "pump-02", "address": "8" }</c>.
/// Температура подшипника (регистры 14-15) в описании двойника не используется: на ней показывается,
/// как через REST API добавить параметр и привязать его к точке данных устройства.
/// </summary>
public static class PumpMotorRegisterMap
{
    public static IReadOnlyDictionary<string, ushort> Addresses { get; } = new Dictionary<string, ushort>
    {
        ["voltage"] = 0,
        ["current"] = 2,
        ["power_factor"] = 4,
        ["winding_temperature"] = 6,
        ["speed"] = 8,
        ["vibration"] = 10,
        ["speed_setpoint"] = 12,
        ["bearing_temperature"] = 14,
    };

    /// <summary>Регистры, в которые можно записывать: уставка частоты вращения.</summary>
    public static IReadOnlySet<string> Writable { get; } = new HashSet<string> { "speed_setpoint" };

    public const int RegisterCount = 16;
}
