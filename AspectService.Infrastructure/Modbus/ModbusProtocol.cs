using System.Buffers.Binary;

namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Общие элементы Modbus TCP. Кадр: заголовок MBAP (идентификатор транзакции, идентификатор
/// протокола 0, длина остатка, адрес устройства) и PDU (код функции и данные). Все числа передаются
/// старшим байтом вперёд. Поддерживаются функции 0x03 - чтение holding-регистров
/// и 0x10 - запись нескольких holding-регистров.
/// </summary>
public static class ModbusProtocol
{
    public const byte ReadHoldingRegisters = 0x03;

    public const byte WriteMultipleRegisters = 0x10;

    /// <summary>Наибольшее число регистров в одном запросе чтения.</summary>
    public const ushort MaxReadCount = 125;

    /// <summary>Наибольшее число регистров в одном запросе записи.</summary>
    public const ushort MaxWriteCount = 123;

    /// <summary>Наибольший адрес значения: оно занимает этот регистр и следующий.</summary>
    public const ushort MaxValueAddress = ushort.MaxValue - 1;

    /// <summary>
    /// Адрес точки данных Modbus в привязке параметра: номер первого из двух holding-регистров (с нуля),
    /// в которых хранится значение float32.
    /// </summary>
    public static bool TryParseAddress(string address, out ushort register) =>
        ushort.TryParse(address, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out register)
        && register <= MaxValueAddress;

    internal const int HeaderLength = 7;
    internal const byte ExceptionFlag = 0x80;

    /// <summary>Вещественное значение занимает два регистра: старшее слово, затем младшее (float32 big-endian).</summary>
    public static (ushort High, ushort Low) ToRegisters(float value)
    {
        var bits = (uint)BitConverter.SingleToInt32Bits(value);
        return ((ushort)(bits >> 16), (ushort)bits);
    }

    public static float FromRegisters(ushort high, ushort low) =>
        BitConverter.Int32BitsToSingle((int)(((uint)high << 16) | low));

    internal static void WriteHeader(Span<byte> frame, ushort transactionId, int pduLength, byte unitId)
    {
        BinaryPrimitives.WriteUInt16BigEndian(frame, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame[2..], 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame[4..], (ushort)(pduLength + 1));
        frame[6] = unitId;
    }
}

/// <summary>Коды исключений Modbus, которые возвращает устройство.</summary>
public enum ModbusExceptionCode : byte
{
    IllegalFunction = 0x01,
    IllegalDataAddress = 0x02,
    IllegalDataValue = 0x03,
    GatewayTargetDeviceFailedToRespond = 0x0B,
}

/// <summary>Устройство ответило исключением Modbus.</summary>
public sealed class ModbusException(ModbusExceptionCode code)
    : Exception($"Устройство Modbus вернуло исключение {(byte)code:X2} ({code}).")
{
    public ModbusExceptionCode Code { get; } = code;
}
