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

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);

        var transactionId = ++_transactionId;
        var request = new byte[ModbusProtocol.HeaderLength + 5];
        ModbusProtocol.WriteHeader(request, transactionId, 5, unitId);
        request[7] = ModbusProtocol.ReadHoldingRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), count);
        await _stream.WriteAsync(request, limit.Token);

        var header = new byte[ModbusProtocol.HeaderLength];
        await _stream.ReadExactlyAsync(header, limit.Token);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != transactionId
            || BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0
            || length is < 3 or > 254)
            throw new IOException("Ответ Modbus не соответствует запросу.");

        var pdu = new byte[length - 1];
        await _stream.ReadExactlyAsync(pdu, limit.Token);

        if (pdu[0] == (ModbusProtocol.ReadHoldingRegisters | ModbusProtocol.ExceptionFlag))
            throw new ModbusException((ModbusExceptionCode)pdu[1]);
        if (pdu[0] != ModbusProtocol.ReadHoldingRegisters || pdu[1] != 2 * count || pdu.Length != 2 + 2 * count)
            throw new IOException("Ответ Modbus не соответствует запросу.");

        var registers = new ushort[count];
        for (var i = 0; i < count; i++)
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(2 + 2 * i));
        return registers;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }
}
