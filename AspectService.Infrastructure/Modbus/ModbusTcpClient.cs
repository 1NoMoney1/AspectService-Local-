using System.Buffers.Binary;
using System.Net.Sockets;

namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Клиент (master) Modbus TCP. Запросы выполняются последовательно: один экземпляр не
/// предназначен для одновременного использования из нескольких потоков.
/// </summary>
public sealed class ModbusTcpClient : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly TimeSpan _timeout;
    private ushort _transactionId;

    private ModbusTcpClient(TcpClient client, TimeSpan timeout)
    {
        _client = client;
        _stream = client.GetStream();
        _timeout = timeout;
    }

    public static async Task<ModbusTcpClient> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            await client.ConnectAsync(host, port, limit.Token);
            return new ModbusTcpClient(client, timeout);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <exception cref="ModbusException">Устройство ответило исключением.</exception>
    /// <exception cref="IOException">Ответ не соответствует протоколу или соединение разорвано.</exception>
    public async Task<ushort[]> ReadHoldingRegistersAsync(byte unitId, ushort address, ushort count, CancellationToken cancellationToken)
    {
        if (count is 0 or > ModbusProtocol.MaxReadCount)
            throw new ArgumentOutOfRangeException(nameof(count), count, $"Можно прочитать от 1 до {ModbusProtocol.MaxReadCount} регистров.");

        var request = new byte[5];
        request[0] = ModbusProtocol.ReadHoldingRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(3), count);

        var pdu = await ExchangeAsync(unitId, request, cancellationToken);
        if (pdu[1] != 2 * count || pdu.Length != 2 + 2 * count)
            throw new IOException("Ответ Modbus не соответствует запросу.");

        var registers = new ushort[count];
        for (var i = 0; i < count; i++)
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(2 + 2 * i));
        return registers;
    }

    /// <summary>Записывает значения в holding-регистры подряд, начиная с <paramref name="address"/> (функция 0x10).</summary>
    /// <exception cref="ModbusException">Устройство ответило исключением.</exception>
    /// <exception cref="IOException">Ответ не соответствует протоколу или соединение разорвано.</exception>
    public async Task WriteRegistersAsync(byte unitId, ushort address, IReadOnlyList<ushort> values, CancellationToken cancellationToken)
    {
        if (values.Count is 0 or > ModbusProtocol.MaxWriteCount)
            throw new ArgumentOutOfRangeException(nameof(values), values.Count, $"Можно записать от 1 до {ModbusProtocol.MaxWriteCount} регистров.");

        var request = new byte[6 + 2 * values.Count];
        request[0] = ModbusProtocol.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(3), (ushort)values.Count);
        request[5] = (byte)(2 * values.Count);
        for (var i = 0; i < values.Count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6 + 2 * i), values[i]);

        var pdu = await ExchangeAsync(unitId, request, cancellationToken);
        if (pdu.Length != 5
            || BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1)) != address
            || BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3)) != values.Count)
            throw new IOException("Ответ Modbus не соответствует запросу.");
    }

    /// <summary>Отправляет PDU запроса и возвращает PDU ответа с тем же кодом функции.</summary>
    private async Task<byte[]> ExchangeAsync(byte unitId, byte[] request, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);

        var transactionId = ++_transactionId;
        var frame = new byte[ModbusProtocol.HeaderLength + request.Length];
        ModbusProtocol.WriteHeader(frame, transactionId, request.Length, unitId);
        request.CopyTo(frame, ModbusProtocol.HeaderLength);
        await _stream.WriteAsync(frame, limit.Token);

        var header = new byte[ModbusProtocol.HeaderLength];
        await _stream.ReadExactlyAsync(header, limit.Token);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != transactionId
            || BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0
            || length is < 3 or > 254)
            throw new IOException("Ответ Modbus не соответствует запросу.");

        var pdu = new byte[length - 1];
        await _stream.ReadExactlyAsync(pdu, limit.Token);

        var function = request[0];
        if (pdu[0] == (function | ModbusProtocol.ExceptionFlag))
            throw new ModbusException((ModbusExceptionCode)pdu[1]);
        if (pdu[0] != function)
            throw new IOException("Ответ Modbus не соответствует запросу.");
        return pdu;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }
}
