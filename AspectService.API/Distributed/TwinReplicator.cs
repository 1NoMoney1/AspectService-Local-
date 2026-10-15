using System.Collections.Concurrent;
using AspectService.API.Services;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.API.Distributed;

/// <summary>
/// Поддерживает реплики подсистем на узле надсистемы: подписан на значения и настройки двойников,
/// которые ведут другие узлы (<c>{root}/twins/{twinId}/values/+</c> и <c>.../settings/+</c>), и применяет
/// их к репликам. Каждое новое значение реплики пересчитывает Eval надсистемы по P_sub, а оценка
/// надсистемы учитывает оценки реплик - так станция считается по насосам, которые ведут другие узлы.
/// </summary>
public sealed class TwinReplicator : IHostedService
{
    private readonly TwinService _twins;
    private readonly MqttBus _bus;
    private readonly string _root;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TwinReplicator> _logger;
    private readonly ConcurrentDictionary<string, bool> _reported = new();

    public TwinReplicator(TwinService twins, MqttBus bus, IOptions<NodeOptions> node, TimeProvider timeProvider, ILogger<TwinReplicator> logger)
    {
        _twins = twins;
        _bus = bus;
        _root = node.Value.TopicRoot;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var replicas = _twins.ReplicaIds;
        if (replicas.Count == 0)
            return Task.CompletedTask;

        _logger.LogInformation("Реплики подсистем, которые ведут другие узлы: {Replicas}", string.Join(", ", replicas));
        foreach (var twinId in replicas)
        {
            _bus.Subscribe(BusTopics.TwinParameters(_root, twinId, BusTopics.Values), (topic, payload) =>
            {
                if (!BusTopics.TryParseTwinParameter(_root, topic, out _, out _, out var parameterId)
                    || !ReadingPayload.TryParse(payload, out var value, out var timestamp))
                {
                    Report(topic, "некорректное сообщение");
                    return;
                }

                var outcome = _twins.ApplyReplica(twinId, parameterId, value, timestamp ?? _timeProvider.GetUtcNow());
                if (outcome is not (IngestionOutcome.Applied or IngestionOutcome.Stale))
                    Report(topic, outcome.ToString());
            });

            _bus.Subscribe(BusTopics.TwinParameters(_root, twinId, BusTopics.Settings), (topic, payload) =>
            {
                if (!BusTopics.TryParseTwinParameter(_root, topic, out _, out _, out var parameterId)
                    || !BusJson.TryDeserialize<SettingsMessage>(payload, out var message))
                {
                    Report(topic, "некорректное сообщение");
                    return;
                }

                bool applied;
                try
                {
                    applied = _twins.ApplyReplicaSettings(twinId, parameterId, message.ToSettings(parameterId));
                }
                catch (ArgumentException)
                {
                    applied = false;
                }

                if (!applied)
                    Report(topic, "настройки не подходят к описанию двойника");
            }, MqttQualityOfServiceLevel.AtLeastOnce);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Та же проблема повторяется с каждым сообщением, поэтому в журнал она пишется один раз.
    private void Report(string topic, string reason)
    {
        if (_reported.TryAdd($"{topic}/{reason}", true))
            _logger.LogWarning("Сообщение из топика {Topic} не применено к реплике: {Reason}", topic, reason);
    }
}
