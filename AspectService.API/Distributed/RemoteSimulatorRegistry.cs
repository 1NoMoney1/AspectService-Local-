using AspectService.API.Services;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.API.Distributed;

/// <summary>
/// Симуляторы в API-шлюзе: состав и состояние берутся из объявлений узлов устройств, а команда
/// внедрить неисправность публикуется в топик <c>{root}/simulators/{deviceId}/fault</c>.
/// </summary>
public sealed class RemoteSimulatorRegistry : ISimulatorRegistry
{
    private readonly NodeDirectory _directory;
    private readonly MqttBus _bus;
    private readonly string _root;

    public RemoteSimulatorRegistry(NodeDirectory directory, MqttBus bus, IOptions<NodeOptions> node)
    {
        _directory = directory;
        _bus = bus;
        _root = node.Value.TopicRoot;
    }

    public IReadOnlyList<ISimulatedDevice> GetAll() =>
        _directory.Nodes
            .SelectMany(node => node.Simulators.Select(simulator => new RemoteSimulatedDevice(this, node, simulator)))
            .DistinctBy(s => s.DeviceId)
            .ToList();

    private void SendFault(NodeAnnouncement node, string deviceId, PumpMotorFault fault)
    {
        if (!node.Online)
            throw new TwinUnavailableException($"Узел «{node.NodeId}» с симулятором «{deviceId}» недоступен.");
        if (!_bus.IsConnected)
            throw new TwinUnavailableException("Нет связи с брокером MQTT.");

        _bus.Post(BusTopics.SimulatorFault(_root, deviceId), BusJson.Serialize(new FaultCommand(fault)), qos: MqttQualityOfServiceLevel.AtLeastOnce);
    }

    /// <summary>Симулятор на узле устройств; неисправность меняется командой по MQTT.</summary>
    private sealed class RemoteSimulatedDevice(RemoteSimulatorRegistry registry, NodeAnnouncement node, SimulatorAnnouncement simulator) : ISimulatedDevice
    {
        public string DeviceId => simulator.DeviceId;

        public string Protocol => simulator.Protocol;

        public bool Enabled => simulator.Enabled && node.Online;

        /// <summary>После команды - заданная неисправность; узел подтвердит её новым объявлением.</summary>
        public PumpMotorFault Fault { get; private set; } = simulator.Fault;

        public void SetFault(PumpMotorFault fault)
        {
            registry.SendFault(node, DeviceId, fault);
            Fault = fault;
        }
    }
}
