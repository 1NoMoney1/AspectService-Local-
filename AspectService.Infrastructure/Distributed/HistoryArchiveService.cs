using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Архив истории распределённой системы: подписан на зафиксированные значения всех двойников
/// (<c>{root}/twins/+/history/+</c>, QoS 1) и пакетами дописывает их в файлы JSON Lines
/// (<see cref="JsonHistoryStore"/>). Сессия на брокере постоянная, поэтому значения, опубликованные,
/// пока архив был остановлен, приходят после его запуска.
/// </summary>
public sealed class HistoryArchiveService : BackgroundService
{
    // Если файлы долго недоступны для записи, самые старые из незаписанных значений отбрасываются.
    private const int MaxUnsaved = 100_000;

    private readonly JsonHistoryStore _store;
    private readonly HistoryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HistoryArchiveService> _logger;
    private readonly Channel<HistoryRecord> _received = Channel.CreateUnbounded<HistoryRecord>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<HistoryRecord> _unsaved = new();

    public HistoryArchiveService(
        MqttBus bus,
        JsonHistoryStore store,
        IOptions<NodeOptions> node,
        IOptions<HistoryOptions> options,
        TimeProvider timeProvider,
        ILogger<HistoryArchiveService> logger)
    {
        _store = store;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        var root = node.Value.TopicRoot;
        bus.Subscribe(BusTopics.AllTwinParameters(root, BusTopics.History), (topic, payload) =>
        {
            if (BusTopics.TryParseTwinParameter(root, topic, out var twinId, out _, out var parameterId)
                && ReadingPayload.TryParse(payload, out var value, out var timestamp)
                && timestamp is { } at)
                _received.Writer.TryWrite(new HistoryRecord(twinId, parameterId, new ParameterSample(at, value)));
            else
                _logger.LogWarning("Некорректное значение истории в топике {Topic}, пропущено", topic);
        }, MqttQualityOfServiceLevel.AtLeastOnce);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Архив истории: {Path}", _store.RootDirectory);

        using var timer = new PeriodicTimer(_options.FlushInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        await FlushAsync(CancellationToken.None);
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        while (_received.Reader.TryRead(out var record))
            _unsaved.Add(record);

        if (_unsaved.Count == 0)
            return;

        try
        {
            await _store.AppendAsync(_unsaved, cancellationToken);
            _unsaved.Clear();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Не удалось записать историю ({Count} значений), повтор при следующей записи", _unsaved.Count);
            if (_unsaved.Count > MaxUnsaved)
                _unsaved.RemoveRange(0, _unsaved.Count - MaxUnsaved);
        }
    }
}
