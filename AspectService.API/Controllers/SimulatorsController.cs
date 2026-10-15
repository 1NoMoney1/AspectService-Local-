using AspectService.API.Contracts;
using AspectService.API.Services;
using AspectService.Infrastructure.Simulation;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Controllers;

/// <summary>Управление симуляторами двигателей: внедрение неисправностей для демонстрации.</summary>
[ApiController]
[Route("api/simulators")]
[Produces("application/json")]
public sealed class SimulatorsController : ControllerBase
{
    private readonly ISimulatorRegistry _simulators;

    public SimulatorsController(ISimulatorRegistry simulators)
    {
        _simulators = simulators;
    }

    /// <summary>Симуляторы и их состояние.</summary>
    [HttpGet]
    public IReadOnlyList<SimulatorResponse> GetAll() => _simulators.GetAll().Select(State).ToList();

    /// <summary>Состояние симулятора устройства.</summary>
    /// <param name="deviceId">Идентификатор устройства, например pump-01 (MQTT) или pump-02 (Modbus TCP).</param>
    [HttpGet("{deviceId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SimulatorResponse> Get(string deviceId) =>
        Find(deviceId) is { } simulator ? State(simulator) : NotFoundProblem(deviceId);

    /// <summary>
    /// Внедряет неисправность: None, Overload, CoolingFailure, BearingWear, VoltageSensorFailure.
    /// </summary>
    /// <param name="deviceId">Идентификатор устройства.</param>
    /// <param name="request">Неисправность; None возвращает двигатель в исправное состояние.</param>
    /// <remarks>В распределённой системе API-шлюз передаёт команду узлу устройства по MQTT.</remarks>
    [HttpPut("{deviceId}/fault")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<SimulatorResponse> SetFault(string deviceId, SimulatorFaultRequest request)
    {
        if (Find(deviceId) is not { } simulator)
            return NotFoundProblem(deviceId);

        simulator.SetFault(request.Fault!.Value);
        return State(simulator);
    }

    private ISimulatedDevice? Find(string deviceId) => _simulators.GetAll().FirstOrDefault(s => s.DeviceId == deviceId);

    private ObjectResult NotFoundProblem(string deviceId) =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Не найдено", detail: $"Симулятор устройства «{deviceId}» не найден.");

    private static SimulatorResponse State(ISimulatedDevice simulator) =>
        new(simulator.DeviceId, simulator.Protocol, simulator.Enabled, simulator.Fault, Enum.GetValues<PumpMotorFault>());
}
