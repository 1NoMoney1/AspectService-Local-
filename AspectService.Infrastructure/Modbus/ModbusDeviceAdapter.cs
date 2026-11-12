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

    /// <summary>
    /// Подключение должно быть настроено. Если устройство на связи, точка читается на пробу отдельным
    /// подключением: привязка к регистрам, которых у устройства нет, отвергается сразу, а не остаётся
    /// параметром без данных. Недоступное устройство проверить нельзя - привязка принимается.
    /// </summary>
    public async Task CheckAsync(string twinId, DataSource source, CancellationToken cancellationToken)
    {
        var deviceId = source.Device ?? twinId;
        var device = _options.Devices.FirstOrDefault(d => d.DeviceId == deviceId)
            ?? throw new DataSourceException(
                $"Подключение к устройству Modbus «{deviceId}» не настроено (Modbus:Devices): есть {Known()}.");
        if (!ModbusProtocol.TryParsePoint(source.Address, source.Format, out var address, out var format))
            throw new DataSourceException($"Адрес «{source.Address}» или формат «{source.Format}» не подходит для Modbus.");

        var count = ModbusProtocol.RegisterCount(format);
        try
        {
            using var client = await ModbusTcpClient.ConnectAsync(device.Host, device.Port, device.Timeout, cancellationToken);
            await client.ReadHoldingRegistersAsync(device.UnitId, address, count, cancellationToken);
        }
        catch (ModbusException ex)
        {
            throw new DataSourceException(
                $"Устройство Modbus «{deviceId}» не отдаёт {Registers(address, count)}: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Привязка {TwinId} к {Source} принята без проверки: устройство {DeviceId} недоступно ({Error})",
                twinId, source, deviceId, ex.Message);
        }

        string Known() => _options.Devices.Count == 0 ? "ни одного" : string.Join(", ", _options.Devices.Select(d => d.DeviceId));
    }

    private static string Registers(ushort address, ushort count) =>
        count == 1 ? $"регистр {address}" : $"регистры {address}-{address + count - 1}";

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
    /// Записывает значение в регистры точки данных в её формате и с учётом масштаба. Команда ждёт ближайшего цикла опроса
    /// устройства; если связи нет, она отменяется по истечении времени ожидания.
    /// </summary>
    public async Task WriteAsync(DeviceCommand command, CancellationToken cancellationToken)
    {
        var device = command.Source.Device ?? command.TwinId;
        var options = _options.Devices.FirstOrDefault(d => d.DeviceId == device);
        if (options is null || !_writes.TryGetValue(device, out var queue))
            throw new DeviceCommandException($"Подключение к устройству Modbus «{device}» не настроено (Modbus:Devices).");
        if (!ModbusProtocol.TryParsePoint(command.Source.Address, command.Source.Format, out var address, out var format))
            throw new DeviceCommandException($"Адрес «{command.Source.Address}» или формат «{command.Source.Format}» не подходит для Modbus.");

        ushort[] registers;
        try
        {
            registers = ModbusProtocol.Encode(format, command.Value / command.Source.Scale);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new DeviceCommandException($"Значение {command.Value} не записать в точку данных {command.Source}: {ex.Message.Split('\n')[0]}", ex);
        }

        var write = new PendingWrite(address, registers);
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
    private List<Point> Points(string deviceId)
    {
        var points = new List<Point>();
        foreach (var binding in _sources.For(SourceProtocols.Modbus).Where(b => b.Device == deviceId))
        {
            if (ModbusProtocol.TryParsePoint(binding.Source.Address, binding.Source.Format, out var address, out var format))
                points.Add(new Point(binding, address, format));
            else if (_reported.TryAdd($"{binding.TwinId}/{binding.ParameterId}/{binding.Source.Address}/{binding.Source.Format}", true))
                _logger.LogWarning("Привязка {TwinId}/{ParameterId}: адрес «{Address}» или формат «{Format}» не подходит для Modbus, параметр не опрашивается",
                    binding.TwinId, binding.ParameterId, binding.Source.Address, binding.Source.Format);
        }

        return points;
    }

    /// <summary>Точка данных устройства: привязка, первый регистр и формат значения.</summary>
    private readonly record struct Point(SourceBinding Binding, ushort Address, ModbusFormat Format)
    {
        public ushort Count => ModbusProtocol.RegisterCount(Format);

        /// <summary>Адрес, следующий за последним регистром значения.</summary>
        public int End => Address + Count;

        /// <summary>Значение параметра: значение точки данных с учётом масштаба.</summary>
        public double Value(ReadOnlySpan<ushort> registers) => ModbusProtocol.Decode(Format, registers) * Binding.Source.Scale;
    }

    /// <summary>Выполняет накопившиеся команды. Ошибка связи прерывает цикл; исключение устройства относится только к своей команде.</summary>
    private static async Task WritePendingAsync(ModbusTcpClient client, ModbusDeviceOptions device, ChannelReader<PendingWrite> writes, CancellationToken cancellationToken)
    {
        while (writes.TryPeek(out var write))
        {
            if (!write.Completion.Task.IsCompleted)
            {
                try
                {
                    await client.WriteRegistersAsync(device.UnitId, write.Address, write.Registers, cancellationToken);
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
        IReadOnlyList<Point> points,
        ChannelWriter<DeviceReading> writer,
        CancellationToken cancellationToken)
    {
        var ordered = points.OrderBy(p => p.Address).ToList();
        for (var first = 0; first < ordered.Count;)
        {
            // Блок - соседние точки, вместе занимающие не больше одного запроса; точки могут перекрываться.
            var start = ordered[first].Address;
            var end = ordered[first].End;
            var last = first;
            while (last + 1 < ordered.Count && Math.Max(end, ordered[last + 1].End) - start <= ModbusProtocol.MaxReadCount)
            {
                last++;
                end = Math.Max(end, ordered[last].End);
            }

            try
            {
                var registers = await client.ReadHoldingRegistersAsync(device.UnitId, start, (ushort)(end - start), cancellationToken);
                var timestamp = _timeProvider.GetUtcNow();
                for (var i = first; i <= last; i++)
                {
                    var point = ordered[i];
                    var value = point.Value(registers.AsSpan(point.Address - start, point.Count));
                    writer.TryWrite(new DeviceReading(point.Binding.TwinId, point.Binding.AspectId, point.Binding.ParameterId, value, timestamp));
                }
            }
            catch (ModbusException)
            {
                // Устройство отвергло блок (например, в нём регистр, которого у устройства нет): точки читаются
                // по одной, чтобы ошибочная привязка не остановила опрос остальных параметров.
                for (var i = first; i <= last; i++)
                    await ReadPointAsync(client, device, ordered[i], writer, cancellationToken);
            }

            first = last + 1;
        }
    }

    private async Task ReadPointAsync(
        ModbusTcpClient client,
        ModbusDeviceOptions device,
        Point point,
        ChannelWriter<DeviceReading> writer,
        CancellationToken cancellationToken)
    {
        var binding = point.Binding;
        try
        {
            var registers = await client.ReadHoldingRegistersAsync(device.UnitId, point.Address, point.Count, cancellationToken);
            writer.TryWrite(new DeviceReading(binding.TwinId, binding.AspectId, binding.ParameterId, point.Value(registers), _timeProvider.GetUtcNow()));
        }
        catch (ModbusException ex)
        {
            if (_reported.TryAdd($"{binding.TwinId}/{binding.ParameterId}/{device.DeviceId}:{point.Address}", true))
                _logger.LogWarning("Привязка {TwinId}/{ParameterId}: устройство {DeviceId} не отдаёт {Registers}: {Error}",
                    binding.TwinId, binding.ParameterId, device.DeviceId, Registers(point.Address, point.Count), ex.Message);
        }
    }

    /// <summary>Команда, ожидающая цикла опроса.</summary>
    private sealed class PendingWrite(ushort address, ushort[] registers)
    {
        public ushort Address { get; } = address;

        public ushort[] Registers { get; } = registers;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
