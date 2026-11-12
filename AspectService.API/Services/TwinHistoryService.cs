using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace AspectService.API.Services;

/// <summary>
/// Сохранение истории параметров в <see cref="IHistoryStore"/>:
/// <list type="bullet">
/// <item>при запуске загружает в двойники историю за окно <see cref="HistoryOptions.MemoryRetention"/>
/// (или хотя бы последнее значение), так что состояние восстанавливается после перезапуска;</item>
/// <item>собирает зафиксированные значения (событие <c>TwinObject.SampleFixed</c>) и пакетами
/// дописывает их в файлы истории;</item>
/// <item>после записи удаляет из памяти значения старше окна.</item>
/// </list>
/// </summary>
/// <remarks>
/// Регистрируется раньше <see cref="TwinIngestionService"/>: история восстанавливается до приёма
/// первых измерений, а при остановке последние значения записываются уже после остановки приёма.
/// Обрабатываются только двойники, которые ведёт процесс: историю реплик сохраняют их узлы.
/// В распределённом режиме хранилище - архив истории на другом узле; если он ещё не запущен,
/// восстановление повторяется несколько раз, а затем двойники начинают работу без истории.
/// </remarks>
public sealed class TwinHistoryService : BackgroundService
{
    // Если файлы долго недоступны для записи, самые старые из незаписанных значений отбрасываются.
    private const int MaxUnsaved = 100_000;

    private const int RestoreAttempts = 5;
    private static readonly TimeSpan FirstRestoreRetryDelay = TimeSpan.FromSeconds(1);

    private readonly TwinService _twins;
    private readonly IHistoryStore _store;
    private readonly HistoryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TwinHistoryService> _logger;
    private readonly Channel<HistoryRecord> _pending = Channel.CreateUnbounded<HistoryRecord>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<HistoryRecord> _unsaved = new();

    public TwinHistoryService(
        TwinService twins,
        IHistoryStore store,
        IOptions<HistoryOptions> options,
        TimeProvider timeProvider,
        ILogger<TwinHistoryService> logger)
    {
        _twins = twins;
        _store = store;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Сохранение истории выключено: история хранится только в памяти");
            return;
        }

        await RestoreAsync(cancellationToken);

        foreach (var model in _twins.OwnedModels)
        {
            var twinId = model.Id;
            model.Parametric.SampleFixed += (parameter, sample) =>
                _pending.Writer.TryWrite(new HistoryRecord(twinId, parameter.Id, sample));
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.FlushInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                // Пока значения не записаны, их нельзя удалять из памяти.
                if (await FlushAsync(stoppingToken))
                    _twins.TrimHistory(_timeProvider.GetUtcNow() - _options.MemoryRetention);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        await FlushAsync(CancellationToken.None);
    }

    private async Task RestoreAsync(CancellationToken cancellationToken)
    {
        var delay = FirstRestoreRetryDelay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var restored = await RestoreOnceAsync(cancellationToken);
                _logger.LogInformation("История параметров: {Store}, восстановлено значений: {Count}", _store, restored);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < RestoreAttempts)
            {
                _logger.LogWarning("История не восстановлена (попытка {Attempt}): {Error}. Повтор через {Delay}", attempt, ex.Message, delay);
                await Task.Delay(delay, _timeProvider, cancellationToken);
                delay *= 2;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("История не восстановлена: {Error}. Двойники начинают работу без неё", ex.Message);
                return;
            }
        }
    }

    /// <summary>Сначала читает всю историю, затем загружает её в двойники, чтобы повтор после ошибки чтения был безопасен.</summary>
    /// <returns>Количество восстановленных значений.</returns>
    private async Task<int> RestoreOnceAsync(CancellationToken cancellationToken)
    {
        var from = _timeProvider.GetUtcNow() - _options.MemoryRetention;
        var loaded = new List<(string TwinId, string ParameterId, IReadOnlyList<ParameterSample> Samples)>();

        foreach (var model in _twins.OwnedModels)
        {
            foreach (var parameter in model.Parametric.Parameters)
            {
                var samples = await _store.GetAsync(model.Id, parameter.Id, from, null, cancellationToken);

                // Сервис был остановлен дольше окна: восстанавливается хотя бы последнее известное значение.
                if (samples.Count == 0 && (await _store.GetNeighborsAsync(model.Id, parameter.Id, from, cancellationToken)).Before is { } last)
                    samples = [last];

                if (samples.Count > 0)
                    loaded.Add((model.Id, parameter.Id, samples));
            }
        }

        foreach (var (twinId, parameterId, samples) in loaded)
            _twins.RestoreHistory(twinId, parameterId, samples);

        return loaded.Sum(l => l.Samples.Count);
    }

    /// <returns><c>true</c>, если все накопленные значения записаны.</returns>
    private async Task<bool> FlushAsync(CancellationToken cancellationToken)
    {
        while (_pending.Reader.TryRead(out var record))
            _unsaved.Add(record);

        if (_unsaved.Count == 0)
            return true;

        // Значения записываются по параметрам: ошибка записи одного параметра не задерживает историю остальных.
        var failed = new List<HistoryRecord>();
        foreach (var parameter in _unsaved.GroupBy(r => (r.TwinId, r.ParameterId)).ToList())
        {
            var records = parameter.ToList();
            try
            {
                await _store.AppendAsync(records, cancellationToken);
            }
            catch (ArgumentException ex)
            {
                // Такие значения не записать и при повторе (например, идентификатор не годится для имени каталога).
                _logger.LogError("История параметра {TwinId}/{ParameterId} не записана и отброшена ({Count} значений): {Error}",
                    parameter.Key.TwinId, parameter.Key.ParameterId, records.Count, ex.Message.Split('\n')[0]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Не удалось записать историю параметра {TwinId}/{ParameterId} ({Count} значений), повтор при следующей записи",
                    parameter.Key.TwinId, parameter.Key.ParameterId, records.Count);
                failed.AddRange(records);
            }
        }

        _unsaved.Clear();
        _unsaved.AddRange(failed);
        if (_unsaved.Count > MaxUnsaved)
        {
            _logger.LogWarning("Отброшено {Count} самых старых незаписанных значений", _unsaved.Count - MaxUnsaved);
            _unsaved.RemoveRange(0, _unsaved.Count - MaxUnsaved);
        }

        return _unsaved.Count == 0;
    }
}
