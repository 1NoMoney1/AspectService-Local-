using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Сервер (slave) Modbus TCP с одним банком holding-регистров. Отвечает на функцию 0x03 (чтение)
/// и, если задан обработчик записи, на функцию 0x10 (запись); на остальные - исключением
/// <see cref="ModbusExceptionCode.IllegalFunction"/>.
/// </summary>
public sealed class ModbusTcpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly byte _unitId;
    private readonly ushort[] _registers;
    private readonly Func<ushort, ushort[], ModbusExceptionCode?>? _onWrite;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = new();
    private Task? _acceptLoop;
    private int _disposed;

    /// <param name="port">Порт; 0 - выбрать свободный (см. <see cref="Port"/>).</param>
    /// <param name="onWrite">
    /// Обработчик записи клиентом: получает адрес и значения регистров и решает, принять ли их
    /// (<c>null</c>) или ответить исключением. Принятые значения записываются в банк регистров.
    /// Если обработчик не задан, запись не поддерживается.
    /// </param>
    public ModbusTcpServer(IPAddress address, int port, byte unitId, int registerCount, Func<ushort, ushort[], ModbusExceptionCode?>? onWrite = null)
    {
        _listener = new TcpListener(address, port);
        _unitId = unitId;
        _registers = new ushort[registerCount];
        _onWrite = onWrite;
    }

    /// <summary>Порт, на котором сервер принимает подключения.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_stop.Token);
    }

    public void WriteRegisters(ushort address, ReadOnlySpan<ushort> values)
    {
        lock (_sync)
            values.CopyTo(_registers.AsSpan(address));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _stop.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
            await _acceptLoop;

        Task[] connections;
        lock (_connections)
            connections = _connections.ToArray();
        await Task.WhenAll(connections);
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            lock (_connections)
            {
                _connections.RemoveAll(t => t.IsCompleted);
                _connections.Add(ServeAsync(client, cancellationToken));
            }
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var _ = client;
        var stream = client.GetStream();
        var header = new byte[ModbusProtocol.HeaderLength];

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, cancellationToken);
                var transactionId = BinaryPrimitives.ReadUInt16BigEndian(header);
                var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                if (protocolId != 0 || length is < 2 or > 254)
                    return;

                var pdu = new byte[length - 1];
                await stream.ReadExactlyAsync(pdu, cancellationToken);

                var response = Handle(header[6], pdu);
                var frame = new byte[ModbusProtocol.HeaderLength + response.Length];
                ModbusProtocol.WriteHeader(frame, transactionId, response.Length, header[6]);
                response.CopyTo(frame, ModbusProtocol.HeaderLength);
                await stream.WriteAsync(frame, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or EndOfStreamException)
        {
            // Клиент отключился или сервер останавливается.
        }
    }

    private byte[] Handle(byte unitId, byte[] pdu)
    {
        var function = pdu[0];
        if (unitId != _unitId)
            return Exception(function, ModbusExceptionCode.GatewayTargetDeviceFailedToRespond);
        if (function == ModbusProtocol.WriteMultipleRegisters && _onWrite is not null)
            return HandleWrite(pdu);
        if (function != ModbusProtocol.ReadHoldingRegisters)
            return Exception(function, ModbusExceptionCode.IllegalFunction);
        if (pdu.Length != 5)
            return Exception(function, ModbusExceptionCode.IllegalDataValue);

        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var count = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (count is 0 or > ModbusProtocol.MaxReadCount)
            return Exception(function, ModbusExceptionCode.IllegalDataValue);
        if (address + count > _registers.Length)
            return Exception(function, ModbusExceptionCode.IllegalDataAddress);

        var response = new byte[2 + 2 * count];
        response[0] = function;
        response[1] = (byte)(2 * count);
        lock (_sync)
        {
            for (var i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + 2 * i), _registers[address + i]);
        }

        return response;
    }

    /// <summary>Функция 0x10: адрес, количество, число байт, значения; ответ - адрес и количество.</summary>
    private byte[] HandleWrite(byte[] pdu)
    {
        var function = pdu[0];
        if (pdu.Length < 6)
            return Exception(function, ModbusExceptionCode.IllegalDataValue);

        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var count = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (count is 0 or > ModbusProtocol.MaxWriteCount || pdu[5] != 2 * count || pdu.Length != 6 + 2 * count)
            return Exception(function, ModbusExceptionCode.IllegalDataValue);
        if (address + count > _registers.Length)
            return Exception(function, ModbusExceptionCode.IllegalDataAddress);

        var values = new ushort[count];
        for (var i = 0; i < count; i++)
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(6 + 2 * i));

        if (_onWrite!(address, values) is { } error)
            return Exception(function, error);

        WriteRegisters(address, values);
        return pdu[..5];
    }

    private static byte[] Exception(byte function, ModbusExceptionCode code) =>
        [(byte)(function | ModbusProtocol.ExceptionFlag), (byte)code];
}
