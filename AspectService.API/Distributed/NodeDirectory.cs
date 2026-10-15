using System.Collections.Concurrent;
using AspectService.API.Contracts;
using AspectService.API.Services;
using AspectService.Infrastructure.Distributed;
using Microsoft.Extensions.Options;

namespace AspectService.API.Distributed;

/// <summary>
/// Каталог узлов в API-шлюзе: строится по объявлениям узлов в топиках <c>{root}/nodes/+</c> (retained).
/// По нему шлюз находит узел, который ведёт двойник, и надсистему двойника.
/// </summary>
public sealed class NodeDirectory : IHostedService, INodeRegistry
{
    private readonly MqttBus _bus;
    private readonly string _root;
    private readonly ILogger<NodeDirectory> _logger;
    private readonly ConcurrentDictionary<string, NodeAnnouncement> _nodes = new();

    public NodeDirectory(MqttBus bus, IOptions<NodeOptions> node, ILogger<NodeDirectory> logger)
    {
        _bus = bus;
        _root = node.Value.TopicRoot;
        _logger = logger;
    }

    /// <summary>Известные узлы, в том числе недоступные.</summary>
    public IReadOnlyList<NodeAnnouncement> Nodes => _nodes.Values.OrderBy(n => n.NodeId, StringComparer.Ordinal).ToList();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _bus.Subscribe(BusTopics.AllNodes(_root), (topic, payload) =>
        {
            if (!BusTopics.TryParseNode(_root, topic, out var nodeId) || !BusJson.TryDeserialize<NodeAnnouncement>(payload, out var announcement))
                return;

            // Сообщение LWT содержит только признак недоступности: состав узла берётся из прошлого объявления.
            var updated = _nodes.AddOrUpdate(
                nodeId,
                announcement,
                (_, previous) => announcement.Online ? announcement : previous with { Online = false });

            _logger.LogInformation(
                "Узел {Node} ({Role}) {State}",
                nodeId, updated.Role, updated.Online ? "в сети" : "недоступен");
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Узел, который ведёт двойник: в первую очередь доступный.</summary>
    public NodeAnnouncement? FindTwinNode(string twinId) =>
        Nodes.Where(n => n.Twins.Any(t => t.Id == twinId)).OrderByDescending(n => n.Online).FirstOrDefault();

    /// <summary>Надсистема двойника: двойник, у которого он указан в подсистемах.</summary>
    public string? ParentOf(string twinId) =>
        Nodes.SelectMany(n => n.Twins).FirstOrDefault(t => t.Subsystems.Contains(twinId))?.Id;

    public IReadOnlyList<NodeResponse> GetNodes() =>
        Nodes.Select(n => new NodeResponse(
                n.NodeId,
                n.Role,
                n.Online,
                n.Url,
                n.Twins.Select(t => t.Id).ToList(),
                n.Simulators.Select(s => s.DeviceId).ToList()))
            .ToList();
}
