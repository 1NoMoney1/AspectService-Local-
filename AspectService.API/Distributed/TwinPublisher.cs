using System.Collections.Concurrent;
using AspectService.API.Services;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Sources;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.API.Distributed;

/// <summary>
/// Публикует результаты узла двойников - то, что он вычислил у себя:
/// <list type="bullet">
/// <item>каждое новое значение vm своих параметров, в том числе вычисленных Eval (<c>.../values/{parameterId}</c>);</item>
/// <item>экспертные значения и критерии, в том числе изменённые через API (<c>.../settings/{parameterId}</c>);</item>
/// <item>привязки параметров к точкам данных устройств (<c>.../sources/{parameterId}</c>): по ним шлюз сбора
/// узнаёт, какие точки опрашивать, - таблица тегов передаётся ему при подключении и при каждом изменении;</item>
/// <item>общую оценку двойника, когда она меняется (<c>.../quality</c>).</item>
/// </list>
/// Все сообщения retained: узел, который подключится позже (например, узел надсистемы), сразу получает
/// последнее состояние. Полное состояние публикуется после каждого подключения к брокеру и повторяется
/// с периодом <see cref="NodeOptions.AnnounceInterval"/>.
/// </summary>
public sealed class TwinPublisher : BackgroundService
{
    private static readonly TimeSpan QualityInterval = TimeSpan.FromSeconds(1);

    private readonly TwinService _twins;
    private readonly SourceRegistry _sources;
    private readonly MqttBus _bus;
    private readonly string _root;
    private readonly TimeSpan _republishInterval;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TwinPublisher> _logger;
    private readonly ConcurrentDictionary<string, QualityStatus> _publishedQuality = new();

    public TwinPublisher(
        TwinService twins,
        SourceRegistry sources,
        MqttBus bus,
        IOptions<NodeOptions> node,
        TimeProvider timeProvider,
        ILogger<TwinPublisher> logger)
    {
        _twins = twins;
        _sources = sources;
        _bus = bus;
        _root = node.Value.TopicRoot;
        _republishInterval = node.Value.AnnounceInterval;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Обработчики вызываются под блокировкой модели: они только ставят сообщения в очередь шины.
        foreach (var model in _twins.OwnedModels)
        {
            var twinId = model.Id;
            model.Parametric.ValueAccepted += (parameter, sample) => _bus.Post(ValueTopic(twinId, parameter.Id), Value(sample), retain: true);
        }

        _twins.SettingsChanged += (twinId, parameterId, settings) =>
            _bus.Post(SettingsTopic(twinId, parameterId), BusJson.Serialize(SettingsMessage.From(settings)), retain: true, MqttQualityOfServiceLevel.AtLeastOnce);

        _sources.Changed += (twinId, parameterId) =>
            _bus.Post(SourceTopic(twinId, parameterId), Source(twinId, parameterId), retain: true, MqttQualityOfServiceLevel.AtLeastOnce);

        _bus.OnConnected(PublishStateAsync);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(QualityInterval, _timeProvider);
        var republishAt = _timeProvider.GetUtcNow() + _republishInterval;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (_timeProvider.GetUtcNow() >= republishAt && _bus.IsConnected)
                {
                    republishAt = _timeProvider.GetUtcNow() + _republishInterval;
                    try
                    {
                        await PublishStateAsync(stoppingToken);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _logger.LogDebug("Состояние двойников не опубликовано: {Error}", ex.Message);
                    }
                }

                foreach (var model in _twins.OwnedModels)
                {
                    var status = _twins.GetStatus(model.Id);
                    if (_publishedQuality.TryGetValue(model.Id, out var published) && published == status)
                        continue;

                    _publishedQuality[model.Id] = status;
                    _bus.Post(BusTopics.TwinQuality(_root, model.Id), Quality(status), retain: true);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Полное состояние своих двойников: после подключения к брокеру.</summary>
    private async Task PublishStateAsync(CancellationToken cancellationToken)
    {
        foreach (var model in _twins.OwnedModels)
        {
            foreach (var parameter in _twins.GetState(model.Id))
            {
                if (parameter.Current is { } current)
                    await _bus.PublishAsync(ValueTopic(model.Id, parameter.ParameterId), Value(current), retain: true, cancellationToken: cancellationToken);
                await _bus.PublishAsync(
                    SettingsTopic(model.Id, parameter.ParameterId),
                    BusJson.Serialize(SettingsMessage.From(parameter.Settings)),
                    retain: true,
                    MqttQualityOfServiceLevel.AtLeastOnce,
                    cancellationToken);
            }

            foreach (var binding in _sources.All.Where(b => b.TwinId == model.Id))
            {
                await _bus.PublishAsync(
                    SourceTopic(binding.TwinId, binding.ParameterId),
                    Source(binding.TwinId, binding.ParameterId),
                    retain: true,
                    MqttQualityOfServiceLevel.AtLeastOnce,
                    cancellationToken);
            }

            var status = _twins.GetStatus(model.Id);
            _publishedQuality[model.Id] = status;
            await _bus.PublishAsync(BusTopics.TwinQuality(_root, model.Id), Quality(status), retain: true, cancellationToken: cancellationToken);
        }
    }

    private string ValueTopic(string twinId, string parameterId) => BusTopics.TwinParameter(_root, twinId, BusTopics.Values, parameterId);

    private string SettingsTopic(string twinId, string parameterId) => BusTopics.TwinParameter(_root, twinId, BusTopics.Settings, parameterId);

    private string SourceTopic(string twinId, string parameterId) => BusTopics.TwinParameter(_root, twinId, BusTopics.Sources, parameterId);

    /// <summary>Текущая привязка параметра; снятая привязка публикуется с <c>source: null</c>.</summary>
    private string Source(string twinId, string parameterId) =>
        BusJson.Serialize(_sources.TryFind(twinId, parameterId, out var binding)
            ? new SourceMessage(binding.AspectId, SourceDocument.From(binding.Source))
            : new SourceMessage("", null));

    private static string Value(ParameterSample sample) => new ReadingPayload(sample.Value, sample.Timestamp).ToJson();

    private string Quality(QualityStatus status) => BusJson.Serialize(new QualityMessage(status, _timeProvider.GetUtcNow()));
}
