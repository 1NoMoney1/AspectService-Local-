namespace AspectService.Infrastructure.Simulation;

/// <summary>
/// Карта holding-регистров контроллера двигателя, работающего по Modbus TCP. Каждое значение
/// занимает два регистра (float32, старшее слово первым). Такую таблицу обычно приводят
/// в документации устройства; её же повторяет секция <c>Modbus:Devices</c> в appsettings.json.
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
    };

    public const int RegisterCount = 12;
}
