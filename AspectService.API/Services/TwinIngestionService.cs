using System.Collections.Concurrent;
using AspectService.Domain.Abstractions;
using AspectService.Infrastructure.Sources;

namespace AspectService.API.Services;

/// <summary>
/// Приём измерений: получает потоки от всех адаптеров протоколов (MQTT, Modbus TCP) и применяет
/// их к двойникам. Какие точки данных читает каждый адаптер, задаёт таблица привязок <see cref="SourceRegistry"/>. Раз в секунду запускает таймер фиксации, чтобы история пополнялась
/// и при молчании датчиков.
/// </summary>
public sealed class TwinIngestionService : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    private readonly IReadOnlyList<IDeviceAdapter> _adapters;
    private readonly TwinService _twins;
    private readonly SourceRegistry _sources;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TwinIngestionService> _logger;
    private readonly ConcurrentDictionary<string, bool> _reported = new();

    public TwinIngestionService(
        IEnumerable<IDeviceAdapter> adapters,
        TwinService twins,
        SourceRegistry sources,
        TimeProvider timeProvider,
        ILogger<TwinIngestionService> logger)
    {
        _adapters = adapters.ToList();
        _twins = twins;
        _sources = sources;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Приём измерений по протоколам: {Protocols}", string.Join(", ", _adapters.Select(a => a.Protocol)));

        var bindings = _sources.All;
        _logger.LogInformation("Привязано к точкам данных устройств параметров: {Count}", bindings.Count);
        foreach (var binding in bindings.Where(b => b.Source.Writable))
        {
            foreach (var other in _sources.SharingPoint(binding))
                _logger.LogWarning(
                    "Точка данных {Source} с доступом на запись привязана к двум параметрам: {TwinId}/{ParameterId} и {OtherTwinId}/{OtherParameterId}. Команды в неё отклоняются",
                    binding.Source, binding.TwinId, binding.ParameterId, other.TwinId, other.ParameterId);
        }

        foreach (var binding in bindings.Where(b => !_adapters.Any(a => a.Serves(b.Source))))
            _logger.LogWarning("Для привязки {TwinId}/{ParameterId} ({Source}) нет драйвера протокола: значения не поступают",
                binding.TwinId, binding.ParameterId, binding.Source);

        await Task.WhenAll(_adapters
            .Select(adapter => ConsumeAsync(adapter, stoppingToken))
            .Append(RunFixationTimerAsync(stoppingToken)));
    }

    private async Task ConsumeAsync(IDeviceAdapter adapter, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var reading in adapter.ReadAllAsync(stoppingToken))
                Report(reading, _twins.Apply(reading));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunFixationTimerAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                _twins.Tick(_timeProvider.GetUtcNow());
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Report(DeviceReading reading, IngestionOutcome outcome)
    {
        if (outcome is IngestionOutcome.Applied or IngestionOutcome.Stale)
            return;

        // Та же проблема повторяется с каждым сообщением, поэтому в журнал она пишется один раз.
        var key = $"{reading.DeviceId}/{reading.AspectId}/{reading.ParameterId}/{outcome}";
        if (_reported.TryAdd(key, true))
            _logger.LogWarning(
                "Измерение {DeviceId}/{AspectId}/{ParameterId} не принято: {Outcome}",
                reading.DeviceId, reading.AspectId, reading.ParameterId, outcome);
    }
}
