using AspectService.API.Contracts;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Options;

namespace AspectService.API.Services;

/// <summary>Симуляторы устройств, доступные через REST API.</summary>
public interface ISimulatorRegistry
{
    IReadOnlyList<ISimulatedDevice> GetAll();
}

/// <summary>Узлы системы, доступные через REST API.</summary>
public interface INodeRegistry
{
    IReadOnlyList<NodeResponse> GetNodes();
}

/// <summary>Симуляторы этого процесса (монолит).</summary>
public sealed class LocalSimulatorRegistry(IEnumerable<ISimulatedDevice> simulators) : ISimulatorRegistry
{
    private readonly IReadOnlyList<ISimulatedDevice> _simulators = simulators.ToList();

    public IReadOnlyList<ISimulatedDevice> GetAll() => _simulators;
}

/// <summary>Монолит или узел двойников знает только о себе.</summary>
public sealed class LocalNodeRegistry(IOptions<NodeOptions> options, TwinService twins, ISimulatorRegistry simulators) : INodeRegistry
{
    public IReadOnlyList<NodeResponse> GetNodes()
    {
        var node = options.Value;
        return
        [
            new NodeResponse(
                node.NodeId,
                node.Role,
                Online: true,
                node.Url,
                twins.OwnedModels.Select(m => m.Id).ToList(),
                simulators.GetAll().Select(s => s.DeviceId).ToList()),
        ];
    }
}
