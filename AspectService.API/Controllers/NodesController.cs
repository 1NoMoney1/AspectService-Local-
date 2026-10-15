using AspectService.API.Contracts;
using AspectService.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Controllers;

/// <summary>Узлы системы и их состояние.</summary>
[ApiController]
[Route("api/nodes")]
[Produces("application/json")]
public sealed class NodesController : ControllerBase
{
    private readonly INodeRegistry _nodes;

    public NodesController(INodeRegistry nodes)
    {
        _nodes = nodes;
    }

    /// <summary>
    /// Узлы: в монолите - сам процесс; в API-шлюзе распределённой системы - все процессы, которые
    /// объявили себя в топиках aspect/nodes/+, с признаком связи с брокером.
    /// </summary>
    [HttpGet]
    public IReadOnlyList<NodeResponse> GetAll() => _nodes.GetNodes();
}
