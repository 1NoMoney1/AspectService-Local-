using AspectService.Domain.Model;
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

    /// <summary>Форматы точек данных Modbus, как они записываются в привязке.</summary>
    public static IReadOnlyList<string> ModbusFormats { get; } = Enum.GetNames<ModbusFormat>().Select(f => f.ToLowerInvariant()).ToList();

    /// <summary>Проверяет, что протокол поддерживается, а адрес и формат соответствуют его схеме.</summary>
    /// <exception cref="ArgumentException">Протокол не поддерживается, адрес или формат некорректен.</exception>
    public static void Validate(DataSource source)
    {
        switch (source.Protocol)
        {
            case Mqtt:
                if (!MqttTopics.IsValidTopic(source.Address))
                    throw new ArgumentException(
                        $"адрес «{source.Address}» не подходит для MQTT: нужен топик без символов подстановки + и #.");
                if (source.Format is not null)
                    throw new ArgumentException(
                        $"формат «{source.Format}» не подходит для MQTT: значение передаётся числом в JSON, формат не задаётся.");
                break;

            case Modbus:
                if (!ModbusProtocol.TryParseAddress(source.Address, out _))
                    throw new ArgumentException(
                        $"адрес «{source.Address}» не подходит для Modbus: нужен номер первого holding-регистра значения, от 0 до {ushort.MaxValue}.");
                if (!ModbusProtocol.TryParseFormat(source.Format, out _))
                    throw new ArgumentException(
                        $"формат «{source.Format}» не подходит для Modbus: допустимы {string.Join(", ", ModbusFormats)}.");
                if (!ModbusProtocol.TryParsePoint(source.Address, source.Format, out _, out _))
                    throw new ArgumentException(
                        $"значение по адресу «{source.Address}» выходит за последний регистр {ushort.MaxValue}.");
                break;

            default:
                throw new ArgumentException(
                    $"протокол «{source.Protocol}» не поддерживается: есть драйверы {string.Join(", ", Supported)}.");
        }
    }

    /// <summary>
    /// Проверяет привязку для параметра заданного типа: кроме схемы адресации, формат точки данных должен
    /// подходить типу. Целочисленный или логический параметр на вещественном регистре не принял бы
    /// ни одного значения с дробной частью.
    /// </summary>
    /// <exception cref="ArgumentException">Привязка некорректна или не подходит типу параметра.</exception>
    public static void Validate(DataSource source, ParameterType type)
    {
        Validate(source);
        if (source.Protocol == Modbus
            && type != ParameterType.Real
            && ModbusProtocol.TryParseFormat(source.Format, out var format)
            && !ModbusProtocol.IsInteger(format))
            throw new ArgumentException(
                $"параметру типа {type} нужен целочисленный формат точки данных Modbus (int16, uint16, int32, uint32), а не {format.ToString().ToLowerInvariant()}.");
    }

    /// <summary>
    /// Ведут ли две привязки к одной точке данных: тот же топик MQTT или пересекающиеся регистры
    /// одного устройства Modbus.
    /// </summary>
    public static bool SamePoint(SourceBinding left, SourceBinding right, ModbusDeviceDirectory? devices = null)
    {
        if (left.Source.Protocol != right.Source.Protocol)
            return false;
        if (left.Source.Protocol != Modbus)
            return left.Source.Address == right.Source.Address;

        return (devices?.Find(left.Device)?.DeviceId ?? left.Device) == (devices?.Find(right.Device)?.DeviceId ?? right.Device)
            && ModbusProtocol.TryParsePoint(left.Source.Address, left.Source.Format, out var a, out var aFormat)
            && ModbusProtocol.TryParsePoint(right.Source.Address, right.Source.Format, out var b, out var bFormat)
            && a < b + ModbusProtocol.RegisterCount(bFormat)
            && b < a + ModbusProtocol.RegisterCount(aFormat);
    }
}
