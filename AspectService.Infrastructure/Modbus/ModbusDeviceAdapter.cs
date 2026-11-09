using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Coupling;
using AspectService.Infrastructure.Sources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Modbus;

/// <summary>
/// Адаптер (драйвер) протокола Modbus TCP. Для каждого подключения из <see cref="ModbusOptions"/> с заданным
/// периодом читает регистры точек данных, к которым привязаны параметры (<see cref="SourceRegistry"/>),
/// и превращает значения в измерения. Таблица привязок читается в каждом цикле опроса, поэтому
/// изменение привязки через REST API действует без перезапуска. Команды (запись уставок) выполняются
/// в том же цикле, перед чтением, по тому же подключению. Modbus не передаёт время измерения,
/// поэтому используется время ответа устройства.
/// </summary>
public sealed class ModbusDeviceAdapter : IDeviceAdapter
{
    private const int BufferCapacity = 10_000;

    private readonly ModbusOptions _options;
    private readonly SourceRegistry _sources;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModbusDeviceAdapter> _logger;
    private readonly Dictionary<string, Channel<PendingWrite>> _writes;
    private readonly ConcurrentDictionary<string, bool> _reported = new();

    public ModbusDeviceAdapter(IOptions<ModbusOptions> options, SourceRegistry sources, TimeProvider timeProvider, ILogger<ModbusDeviceAdapter> logger)
    {
        _options = options.Value;
        _sources = sources;
        _timeProvider = timeProvider;
        _logger = logger;

        foreach (var device in _options.Devices)
        {
            if (string.IsNullOrWhiteSpace(device.DeviceId))
                throw new ArgumentException("Modbus: у подключения не задан DeviceId.");
        }

        var duplicate = _options.Devices.GroupBy(d => d.DeviceId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Modbus: подключение «{duplicate.Key}» задано дважды.");

        _writes = _options.Devices.ToDictionary(d => d.DeviceId, _ => Channel.CreateUnbounded<PendingWrite>());
    }

    public string Protocol => "Modbus TCP";

    public bool Serves(DataSource source) => source.Protocol == SourceProtocols.Modbus;

    public async IAsyncEnumerable<DeviceReading> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var readings = Channel.CreateBounded<DeviceReading>(new BoundedChannelOptions(BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        foreach (var device in _sources.For(SourceProtocols.Modbus).Select(b => b.Device).Distinct())
        {
            if (!_writes.ContainsKey(device))
                _logger.LogWarning("Параметры привязаны к устройству Modbus «{Device}», но подключение к нему не настроено (Modbus:Devices)", device);
        }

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

    /// <summary>
    /// Записывает значение float32 в пару регистров точки данных. Команда ждёт ближайшего цикла опроса
    /// устройства; если связи нет, она отменяется по истечении времени ожидания.
    /// </summary>
    public async Task WriteAsync(DeviceCommand command, CancellationToken cancellationToken)
    {
        var device = command.Source.Device ?? command.TwinId;
        var options = _options.Devices.FirstOrDefault(d => d.DeviceId == device);
        if (options is null || !_writes.TryGetValue(device, out var queue))
            throw new DeviceCommandException($"Подключение к устройству Modbus «{device}» не настроено (Modbus:Devices).");
        if (!ModbusProtocol.TryParseAddress(command.Source.Address, out var address))
            throw new DeviceCommandException($"Адрес «{command.Source.Address}» не подходит для Modbus.");

        var write = new PendingWrite(address, (float)command.Value);
        queue.Writer.TryWrite(write);

        var timeout = options.PollInterval + options.Timeout;
        try
        {
            await write.Completion.Task.WaitAsync(timeout, _timeProvider, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            write.Completion.TrySetCanceled();
            throw new DeviceCommandException(
                $"Устройство Modbus «{device}» ({options.Host}:{options.Port}) не приняло команду за {timeout.TotalSeconds:0.#} с: нет связи.", ex);
        }
        catch (ModbusException ex)
        {
            throw new DeviceCommandException($"Устройство Modbus «{device}» отклонило команду: {ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new DeviceCommandException($"Ошибка связи с устройством Modbus «{device}»: {ex.Message}", ex);
        }
    }

    private async Task PollAsync(ModbusDeviceOptions device, ChannelWriter<DeviceReading> writer, CancellationToken cancellationToken)
    {
        var writes = _writes[device.DeviceId].Reader;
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
                    var points = Points(device.DeviceId);
                    if (points.Count > 0 || writes.TryPeek(out _))
                    {
                        client ??= await ModbusTcpClient.ConnectAsync(device.Host, device.Port, device.Timeout, cancellationToken);
                        await WritePendingAsync(client, device, writes, cancellationToken);
                        await ReadPointsAsync(client, device, points, writer, cancellationToken);

                        if (!connected)
                        {
                            _logger.LogInformation("Опрос {DeviceId} по Modbus TCP {Host}:{Port} идёт", device.DeviceId, device.Host, device.Port);
                            connected = true;
                            reported = false;
                        }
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

    /// <summary>Точки данных устройства из таблицы привязок; привязка с некорректным адресом пропускается.</summary>
    private List<(SourceBinding Binding, ushort Address)> Points(string deviceId)
    {
        var points = new List<(SourceBinding, ushort)>();
        foreach (var binding in _sources.For(SourceProtocols.Modbus).Where(b => b.Device == deviceId))
        {
            if (ModbusProtocol.TryParseAddress(binding.Source.Address, out var address))
                points.Add((binding, address));
            else if (_reported.TryAdd($"{binding.TwinId}/{binding.ParameterId}/{binding.Source.Address}", true))
                _logger.LogWarning("Привязка {TwinId}/{ParameterId}: адрес «{Address}» не подходит для Modbus, параметр не опрашивается",
                    binding.TwinId, binding.ParameterId, binding.Source.Address);
        }

        return points;
    }

    /// <summary>Выполняет накопившиеся команды. Ошибка связи прерывает цикл; исключение устройства относится только к своей команде.</summary>
    private static async Task WritePendingAsync(ModbusTcpClient client, ModbusDeviceOptions device, ChannelReader<PendingWrite> writes, CancellationToken cancellationToken)
    {
        while (writes.TryPeek(out var write))
        {
            if (!write.Completion.Task.IsCompleted)
            {
                var (high, low) = ModbusProtocol.ToRegisters(write.Value);
                try
                {
                    await client.WriteRegistersAsync(device.UnitId, write.Address, [high, low], cancellationToken);
                    write.Completion.TrySetResult();
                }
                catch (ModbusException ex)
                {
                    write.Completion.TrySetException(ex);
                }
            }

            writes.TryRead(out _);
        }
    }

    /// <summary>
    /// Читает регистры точек данных: соседние точки - одним запросом, далёкие друг от друга - несколькими,
    /// чтобы запрос не превышал <see cref="ModbusProtocol.MaxReadCount"/> регистров.
    /// </summary>
    private async Task ReadPointsAsync(
        ModbusTcpClient client,
        ModbusDeviceOptions device,
        IReadOnlyList<(SourceBinding Binding, ushort Address)> points,
        ChannelWriter<DeviceReading> writer,
        CancellationToken cancellationToken)
    {
        var ordered = points.OrderBy(p => p.Address).ToList();
        for (var first = 0; first < ordered.Count;)
        {
            var start = ordered[first].Address;
            var last = first;
            while (last + 1 < ordered.Count && ordered[last + 1].Address + 2 - start <= ModbusProtocol.MaxReadCount)
                last++;

            var count = (ushort)(ordered[last].Address + 2 - start);
            try
            {
                var registers = await client.ReadHoldingRegistersAsync(device.UnitId, start, count, cancellationToken);
                var timestamp = _timeProvider.GetUtcNow();
                for (var i = first; i <= last; i++)
                {
                    var (binding, address) = ordered[i];
                    var offset = address - start;
                    var value = ModbusProtocol.FromRegisters(registers[offset], registers[offset + 1]);
                    writer.TryWrite(new DeviceReading(binding.TwinId, binding.AspectId, binding.ParameterId, value, timestamp));
                }
            }
            catch (ModbusException)
            {
                // Устройство отвергло блок (например, в нём регистр, которого у устройства нет): точки читаются
                // по одной, чтобы ошибочная привязка не остановила опрос остальных параметров.
                for (var i = first; i <= last; i++)
                    await ReadPointAsync(client, device, ordered[i].Binding, ordered[i].Address, writer, cancellationToken);
            }

            first = last + 1;
        }
    }

    private async Task ReadPointAsync(
        ModbusTcpClient client,
        ModbusDeviceOptions device,
        SourceBinding binding,
        ushort address,
        ChannelWriter<DeviceReading> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var registers = await client.ReadHoldingRegistersAsync(device.UnitId, address, 2, cancellationToken);
            var value = ModbusProtocol.FromRegisters(registers[0], registers[1]);
            writer.TryWrite(new DeviceReading(binding.TwinId, binding.AspectId, binding.ParameterId, value, _timeProvider.GetUtcNow()));
        }
        catch (ModbusException ex)
        {
            if (_reported.TryAdd($"{binding.TwinId}/{binding.ParameterId}/{device.DeviceId}:{address}", true))
                _logger.LogWarning("Привязка {TwinId}/{ParameterId}: устройство {DeviceId} не отдаёт регистры {Address}-{Next}: {Error}",
                    binding.TwinId, binding.ParameterId, device.DeviceId, address, address + 1, ex.Message);
        }
    }

    /// <summary>Команда, ожидающая цикла опроса.</summary>
    private sealed class PendingWrite(ushort address, float value)
    {
        public ushort Address { get; } = address;

        public float Value { get; } = value;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
