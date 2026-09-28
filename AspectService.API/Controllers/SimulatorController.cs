using AspectService.API.Contracts;
using AspectService.Infrastructure.Simulation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AspectService.API.Controllers;

/// <summary>Управление симулятором двигателя: внедрение неисправностей для демонстрации.</summary>
[ApiController]
[Route("api/simulator")]
[Produces("application/json")]
public sealed class SimulatorController : ControllerBase
{
    private readonly PumpMotorSimulator _simulator;
    private readonly SimulatorOptions _options;

    public SimulatorController(PumpMotorSimulator simulator, IOptions<SimulatorOptions> options)
    {
        _simulator = simulator;
        _options = options.Value;
    }

    /// <summary>Состояние симулятора.</summary>
    [HttpGet]
    public SimulatorResponse Get() => State();

    /// <summary>
    /// Внедряет неисправность: None, Overload, CoolingFailure, BearingWear, VoltageSensorFailure.
    /// </summary>
    /// <param name="request">Неисправность; None возвращает двигатель в исправное состояние.</param>
    [HttpPut("fault")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public SimulatorResponse SetFault(SimulatorFaultRequest request)
    {
        _simulator.SetFault(request.Fault!.Value);
        return State();
    }

    private SimulatorResponse State() =>
        new(_simulator.DeviceId, _options.Enabled, _simulator.Fault, Enum.GetValues<PumpMotorFault>());
}
