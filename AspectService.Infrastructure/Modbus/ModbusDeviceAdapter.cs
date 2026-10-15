using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Адаптер протокола Modbus TCP: с заданным периодом опрашивает устройства, читает блок
/// регистров, покрывающий все параметры из карты, и превращает значения в измерения.
/// Modbus не передаёт время измерения, поэтому используется время ответа устройства.
/// </summary>
public sealed class ModbusDeviceAdapter : IDeviceAdapter
{
    private const int BufferCapacity = 10_000;

    private readonly ModbusOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModbusDeviceAdapter> _logger;

    public ModbusDeviceAdapter(IOptions<ModbusOptions> options, TimeProvider timeProvider, ILogger<ModbusDeviceAdapter> logger)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        foreach (var device in _options.Devices)
            Validate(device);
    }

    public string Protocol => "Modbus TCP";

    public async IAsyncEnumerable<DeviceReading> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var readings = Channel.CreateBounded<DeviceReading>(new BoundedChannelOptions(BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var polling = _options.Devices.Select(device => PollAsync(device, readings.Writer, stop.Token)).ToList();
        try
        {
            await foreach (var reading in readings.Reader.ReadAllAsync(cancellationToken))
                yield return reading;
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(polling);
        }
    }

    private async Task PollAsync(ModbusDeviceOptions device, ChannelWriter<DeviceReading> writer, CancellationToken cancellationToken)
    {
        var start = device.Registers.Min(r => r.Address);
        var count = (ushort)(device.Registers.Max(r => r.Address) + 2 - start);
        ModbusTcpClient? client = null;
        // Журнал: сообщение о начале опроса и об ошибке - по одному на каждое изменение состояния связи.
        var connected = false;
        var reported = false;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    client ??= await ModbusTcpClient.ConnectAsync(device.Host, device.Port, device.Timeout, cancellationToken);
                    var registers = await client.ReadHoldingRegistersAsync(device.UnitId, start, count, cancellationToken);
                    var timestamp = _timeProvider.GetUtcNow();

                    if (!connected)
                    {
                        _logger.LogInformation("Опрос {DeviceId} по Modbus TCP {Host}:{Port} идёт", device.DeviceId, device.Host, device.Port);
                        connected = true;
                        reported = false;
                    }

                    foreach (var register in device.Registers)
                    {
                        var offset = register.Address - start;
                        var value = ModbusProtocol.FromRegisters(registers[offset], registers[offset + 1]);
                        writer.TryWrite(new DeviceReading(device.DeviceId, register.AspectId, register.ParameterId, value, timestamp));
                    }

                    await Task.Delay(device.PollInterval, _timeProvider, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    if (!reported)
                        _logger.LogWarning(
                            "Ошибка опроса {DeviceId} по Modbus TCP {Host}:{Port}: {Error}. Повтор через {Delay}",
                            device.DeviceId, device.Host, device.Port, ex.Message, device.ReconnectDelay);
                    reported = true;
                    connected = false;

                    client?.Dispose();
                    client = null;
                    await Task.Delay(device.ReconnectDelay, _timeProvider, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            client?.Dispose();
        }
    }

    private static void Validate(ModbusDeviceOptions device)
    {
        if (string.IsNullOrWhiteSpace(device.DeviceId))
            throw new ArgumentException("Modbus: у устройства не задан DeviceId.");
        if (device.Registers.Count == 0)
            throw new ArgumentException($"Modbus: у устройства «{device.DeviceId}» не задана карта регистров.");

        var span = device.Registers.Max(r => r.Address) + 2 - device.Registers.Min(r => r.Address);
        if (span > ModbusProtocol.MaxReadCount)
            throw new ArgumentException(
                $"Modbus: регистры устройства «{device.DeviceId}» занимают {span} адресов, а за один запрос читается не больше {ModbusProtocol.MaxReadCount}.");
    }
}
