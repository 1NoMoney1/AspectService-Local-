namespace AspectService.Infrastructure.Simulation;

/// <summary>Симулируемое устройство, в которое можно внедрять неисправности.</summary>
public interface ISimulatedDevice
{
    string DeviceId { get; }

    /// <summary>Протокол, по которому устройство передаёт данные.</summary>
    string Protocol { get; }

    bool Enabled { get; }

    PumpMotorFault Fault { get; }

    void SetFault(PumpMotorFault fault);
}
