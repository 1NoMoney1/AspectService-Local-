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

    /// <summary>
    /// Адрес точки данных Modbus в привязке параметра: номер первого holding-регистра значения (с нуля).
    /// Сколько регистров занимает значение, задаёт формат (<see cref="ModbusFormat"/>).
    /// </summary>
    public static bool TryParseAddress(string address, out ushort register) =>
        ushort.TryParse(address, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out register);

    /// <summary>Формат точки данных из привязки; не задан - <see cref="ModbusFormat.Float32"/>.</summary>
    public static bool TryParseFormat(string? format, out ModbusFormat result)
    {
        result = ModbusFormat.Float32;
        // Enum.TryParse принимает и числа («1»): форматом считается только имя.
        return format is null || (format.Length > 0 && char.IsLetter(format[0]) && Enum.TryParse(format, ignoreCase: true, out result) && Enum.IsDefined(result));
    }

    /// <summary>Сколько регистров занимает значение.</summary>
    public static ushort RegisterCount(ModbusFormat format) => format is ModbusFormat.Int16 or ModbusFormat.UInt16 ? (ushort)1 : (ushort)2;

    /// <summary>Хранит ли формат только целые значения.</summary>
    public static bool IsInteger(ModbusFormat format) => format != ModbusFormat.Float32;

    /// <summary>Разбирает адрес и формат точки данных и проверяет, что значение помещается в адресное пространство.</summary>
    public static bool TryParsePoint(string address, string? format, out ushort register, out ModbusFormat parsedFormat)
    {
        parsedFormat = ModbusFormat.Float32;
        return TryParseAddress(address, out register)
            && TryParseFormat(format, out parsedFormat)
            && register + RegisterCount(parsedFormat) - 1 <= ushort.MaxValue;
    }

    /// <summary>Значение из регистров; двухрегистровые значения - старшее слово первым.</summary>
    public static double Decode(ModbusFormat format, ReadOnlySpan<ushort> registers) => format switch
    {
        ModbusFormat.Int16 => (short)registers[0],
        ModbusFormat.UInt16 => registers[0],
        ModbusFormat.Int32 => (int)(((uint)registers[0] << 16) | registers[1]),
        ModbusFormat.UInt32 => ((uint)registers[0] << 16) | registers[1],
        _ => FromRegisters(registers[0], registers[1]),
    };

    /// <summary>Регистры для записи значения. Целые форматы принимают значение, округлённое до целого.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Значение не помещается в формат.</exception>
    public static ushort[] Encode(ModbusFormat format, double value)
    {
        if (format == ModbusFormat.Float32)
        {
            var (high, low) = ToRegisters((float)value);
            return [high, low];
        }

        var (min, max) = format switch
        {
            ModbusFormat.Int16 => ((double)short.MinValue, (double)short.MaxValue),
            ModbusFormat.UInt16 => (0d, (double)ushort.MaxValue),
            ModbusFormat.Int32 => ((double)int.MinValue, (double)int.MaxValue),
            _ => (0d, (double)uint.MaxValue),
        };
        var rounded = Math.Round(value);
        if (!double.IsFinite(rounded) || rounded < min || rounded > max)
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Значение не помещается в формат {format} [{min}; {max}].");

        var bits = format is ModbusFormat.Int16 or ModbusFormat.Int32 ? (uint)(long)rounded : (uint)rounded;
        return RegisterCount(format) == 1 ? [(ushort)bits] : [(ushort)(bits >> 16), (ushort)bits];
    }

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

/// <summary>Представление значения в holding-регистрах.</summary>
public enum ModbusFormat
{
    /// <summary>Вещественное число, два регистра.</summary>
    Float32,

    /// <summary>Целое со знаком, один регистр.</summary>
    Int16,

    /// <summary>Целое без знака, один регистр.</summary>
    UInt16,

    /// <summary>Целое со знаком, два регистра.</summary>
    Int32,

    /// <summary>Целое без знака, два регистра.</summary>
    UInt32,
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
