using AspectService.API.Services;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.API.Distributed;

/// <summary>
/// Объявляет узел в топике <c>{root}/nodes/{nodeId}</c> (retained): роль, адрес REST API, двойники
/// и симуляторы узла. Объявление публикуется при каждом подключении к брокеру и при изменении состава;
/// если связь оборвётся, брокер сам опубликует, что узел недоступен (LWT, см. <see cref="MqttBus"/>).
/// API-шлюз узнаёт об узлах только из этих сообщений, поэтому узлы можно добавлять без его настройки.
/// Объявление повторяется с периодом <see cref="NodeOptions.AnnounceInterval"/>.
/// </summary>
public sealed class NodeAnnouncer : BackgroundService
{
    private readonly MqttBus _bus;
    private readonly NodeOptions _node;
    private readonly TwinService? _twins;
    private readonly IReadOnlyList<ISimulatedDevice> _simulators;
    private readonly TimeProvider _timeProvider;

    public NodeAnnouncer(MqttBus bus, IOptions<NodeOptions> node, IServiceProvider services, TimeProvider timeProvider)
    {
        _bus = bus;
        _timeProvider = timeProvider;
        _node = node.Value;
        _twins = services.GetService<TwinService>();
        // Выключенный симулятор на узле не работает: устройство с тем же идентификатором может быть на другом узле.
        _simulators = services.GetServices<ISimulatedDevice>().Where(s => s.Enabled).ToList();
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _bus.OnConnected(token => _bus.PublishAsync(Topic, Payload(), retain: true, MqttQualityOfServiceLevel.AtLeastOnce, token));
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_node.AnnounceInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                Republish();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Публикует объявление заново, например после смены неисправности симулятора.</summary>
    public void Republish() => _bus.Post(Topic, Payload(), retain: true, MqttQualityOfServiceLevel.AtLeastOnce);

    private string Topic => BusTopics.Node(_node.TopicRoot, _node.NodeId);

    private string Payload()
    {
        var twins = _twins?.OwnedModels
            .Select(m => new TwinAnnouncement(m.Id, m.Parametric.Name, m.Subsystems.Select(s => s.Id).ToList()))
            .ToList() ?? [];
        var simulators = _simulators
            .Select(s => new SimulatorAnnouncement(s.DeviceId, s.Protocol, s.Enabled, s.Fault))
            .ToList();
        return BusJson.Serialize(new NodeAnnouncement(_node.NodeId, _node.Role, Online: true, _node.Url, twins, simulators));
    }
}
