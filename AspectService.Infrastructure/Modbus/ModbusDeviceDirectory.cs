using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Modbus;

/// <summary>Локальная привязка постоянных DID и имён подключений к маршрутам Modbus TCP.</summary>
public sealed partial class ModbusDeviceDirectory
{
    private readonly Dictionary<string, ModbusDeviceOptions> _byId = new(StringComparer.Ordinal);

    public IReadOnlyList<ModbusDeviceOptions> Devices { get; }

    public ModbusDeviceDirectory(IOptions<ModbusOptions> options)
    {
        Devices = options.Value.Devices;
        foreach (var device in Devices)
        {
            if (string.IsNullOrWhiteSpace(device.DeviceId) || device.DeviceId.StartsWith("did:", StringComparison.Ordinal))
                throw new ArgumentException("Modbus: задайте имя подключения в DeviceId и идентификатор устройства в Did.");
            Register(device.DeviceId, device);
            if (device.Did is { } did)
            {
                if (!DidSyntax().IsMatch(did))
                    throw new ArgumentException($"Modbus: некорректный DID устройства «{device.DeviceId}».");
                Register(did, device);
            }
        }
    }

    public ModbusDeviceOptions? Find(string identity) => _byId.GetValueOrDefault(identity);

    private void Register(string identity, ModbusDeviceOptions device)
    {
        if (!_byId.TryAdd(identity, device))
            throw new ArgumentException($"Modbus: идентификатор «{identity}» задан дважды.");
    }

    // DID Core: bare DID, без пути, query или фрагмента.
    [GeneratedRegex(@"\Adid:[a-z0-9]+:(?:[A-Za-z0-9._:-]|%[0-9A-Fa-f]{2})*(?:[A-Za-z0-9._-]|%[0-9A-Fa-f]{2})\z", RegexOptions.NonBacktracking)]
    private static partial Regex DidSyntax();
}
