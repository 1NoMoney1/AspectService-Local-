using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.API.Distributed;

/// <summary>
/// Узел устройств: принимает команды внедрения неисправностей из топиков <c>{root}/simulators/{deviceId}/fault</c>,
/// которые публикует API-шлюз, и объявляет новое состояние симулятора.
/// </summary>
public sealed class SimulatorControlService : IHostedService
{
    private readonly MqttBus _bus;
    private readonly NodeAnnouncer _announcer;
    private readonly IReadOnlyList<ISimulatedDevice> _simulators;
    private readonly string _root;
    private readonly ILogger<SimulatorControlService> _logger;

    public SimulatorControlService(
        MqttBus bus,
        NodeAnnouncer announcer,
        IEnumerable<ISimulatedDevice> simulators,
        IOptions<NodeOptions> node,
        ILogger<SimulatorControlService> logger)
    {
        _bus = bus;
        _announcer = announcer;
        _simulators = simulators.Where(s => s.Enabled).ToList();
        _root = node.Value.TopicRoot;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var simulator in _simulators)
        {
            _bus.Subscribe(BusTopics.SimulatorFault(_root, simulator.DeviceId), (topic, payload) =>
            {
                if (!BusJson.TryDeserialize<FaultCommand>(payload, out var command))
                {
                    _logger.LogWarning("Некорректная команда в топике {Topic}, пропущена", topic);
                    return;
                }

                simulator.SetFault(command.Fault);
                _announcer.Republish();
            }, MqttQualityOfServiceLevel.AtLeastOnce);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
