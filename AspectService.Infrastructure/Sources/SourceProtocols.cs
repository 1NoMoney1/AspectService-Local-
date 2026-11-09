using AspectService.Domain.Model.Coupling;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Mqtt;

namespace AspectService.Infrastructure.Sources;

/// <summary>
/// Протоколы, для которых в системе есть драйверы, и схемы адресации их точек данных. Модель хранит адрес
/// как строку; проверить его может только драйвер протокола. Новый протокол (например, OPC UA с адресами
/// вида <c>ns=2;s=Pump01.Speed</c>) добавляется реализацией <see cref="Domain.Abstractions.IDeviceAdapter"/>
/// и строкой в <see cref="Validate"/>.
/// </summary>
public static class SourceProtocols
{
    public const string Mqtt = "mqtt";

    public const string Modbus = "modbus";

    public static IReadOnlyList<string> Supported { get; } = [Mqtt, Modbus];

    /// <summary>Проверяет, что протокол поддерживается, а адрес соответствует его схеме.</summary>
    /// <exception cref="ArgumentException">Протокол не поддерживается или адрес некорректен.</exception>
    public static void Validate(DataSource source)
    {
        switch (source.Protocol)
        {
            case Mqtt:
                if (!MqttTopics.IsValidTopic(source.Address))
                    throw new ArgumentException(
                        $"адрес «{source.Address}» не подходит для MQTT: нужен топик без символов подстановки + и #.");
                break;

            case Modbus:
                if (!ModbusProtocol.TryParseAddress(source.Address, out _))
                    throw new ArgumentException(
                        $"адрес «{source.Address}» не подходит для Modbus: нужен номер первого из двух holding-регистров со значением float32, от 0 до {ModbusProtocol.MaxValueAddress}.");
                break;

            default:
                throw new ArgumentException(
                    $"протокол «{source.Protocol}» не поддерживается: есть драйверы {string.Join(", ", Supported)}.");
        }
    }
}
