using AspectService.Domain.Abstractions;

namespace AspectService.API.Services;

/// <summary>
/// Приём измерений: получает поток от адаптера протокола и применяет его к двойникам.
/// Раз в секунду запускает таймер фиксации, чтобы история пополнялась и при молчании датчиков.
/// </summary>
public sealed class TwinIngestionService : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    private readonly IDeviceAdapter _adapter;
    private readonly TwinService _twins;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TwinIngestionService> _logger;
    private readonly HashSet<string> _reported = new();

    public TwinIngestionService(
        IDeviceAdapter adapter,
        TwinService twins,
        TimeProvider timeProvider,
        ILogger<TwinIngestionService> logger)
    {
        _adapter = adapter;
        _twins = twins;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Приём измерений по протоколу {Protocol}", _adapter.Protocol);
        var fixationTimer = RunFixationTimerAsync(stoppingToken);

        try
        {
            await foreach (var reading in _adapter.ReadAllAsync(stoppingToken))
                Report(reading, _twins.Apply(reading));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        await fixationTimer;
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
        if (_reported.Add(key))
            _logger.LogWarning(
                "Измерение {DeviceId}/{AspectId}/{ParameterId} не принято: {Outcome}",
                reading.DeviceId, reading.AspectId, reading.ParameterId, outcome);
    }
}
