namespace AspectService.Infrastructure.Simulation;

/// <summary>Показание одного датчика симулятора.</summary>
public readonly record struct SimulatedReading(string AspectId, string ParameterId, double Value);

/// <summary>
/// Упрощённая модель асинхронного двигателя насоса 11 кВт (docs/model.md).
/// Показания = медленные колебания режима + шум датчиков; температура обмотки меняется
/// инерционно (апериодическое звено с постоянной времени 120 с).
/// При одинаковом <c>seed</c> модель выдаёт одинаковую последовательность показаний.
/// </summary>
public sealed class PumpMotorModel
{
    private const double NominalVoltage = 380;
    private const double NominalCurrent = 22;
    private const double NominalPowerFactor = 0.85;
    private const double SynchronousSpeed = 1500;
    private const double NominalSlip = 40;
    private const double BaseTemperature = 40;
    private const double NominalHeating = 40;
    private const double CoolingFailureHeating = 50;
    private const double ThermalTimeConstant = 120;
    private const double NominalVibration = 1.8;
    private const double WearRate = 0.01;
    private const double MaxWear = 12;
    private const double OverloadFactor = 1.3;
    private const double FailedVoltageSensorValue = 999.9;

    private readonly Random _random;
    private double _time;
    private double _temperature = BaseTemperature + NominalHeating;
    private double _wear;

    public PumpMotorModel(int? seed = null)
    {
        _random = seed is { } s ? new Random(s) : new Random();
    }

    public PumpMotorFault Fault { get; set; }

    /// <summary>Время, прошедшее с начала моделирования.</summary>
    public TimeSpan Elapsed => TimeSpan.FromSeconds(_time);

    /// <summary>Продвигает модель на <paramref name="step"/> и возвращает показания датчиков.</summary>
    public IReadOnlyList<SimulatedReading> Step(TimeSpan step)
    {
        var dt = step.TotalSeconds;
        _time += dt;

        // Нагрузка на валу медленно колеблется в пределах ±3 % от номинальной.
        var load = 1 + 0.03 * Math.Sin(2 * Math.PI * _time / 120);
        if (Fault == PumpMotorFault.Overload)
            load *= OverloadFactor;

        var voltage = NominalVoltage + 3 * Math.Sin(2 * Math.PI * _time / 300);
        var current = NominalCurrent * load;
        var powerFactor = NominalPowerFactor;
        var speed = SynchronousSpeed - NominalSlip * load;

        // Потери в меди пропорциональны квадрату тока.
        var targetTemperature = BaseTemperature + NominalHeating * load * load;
        if (Fault == PumpMotorFault.CoolingFailure)
            targetTemperature += CoolingFailureHeating;
        _temperature += (targetTemperature - _temperature) * (1 - Math.Exp(-dt / ThermalTimeConstant));

        _wear = Fault == PumpMotorFault.BearingWear ? Math.Min(_wear + WearRate * dt, MaxWear) : 0;

        var measuredVoltage = Fault == PumpMotorFault.VoltageSensorFailure
            ? FailedVoltageSensorValue
            : voltage + Noise(1);

        return
        [
            new("electrical", "voltage", measuredVoltage),
            new("electrical", "current", Math.Max(0, current + Noise(0.2))),
            new("electrical", "power_factor", Math.Clamp(powerFactor + Noise(0.005), 0, 1)),
            new("thermal", "winding_temperature", _temperature + Noise(0.2)),
            new("mechanical", "speed", speed + Noise(1)),
            new("mechanical", "vibration", Math.Max(0, NominalVibration + _wear + Noise(0.05))),
        ];
    }

    /// <summary>Нормально распределённый шум (преобразование Бокса — Мюллера).</summary>
    private double Noise(double sigma)
    {
        var u1 = 1 - _random.NextDouble();
        var u2 = _random.NextDouble();
        return sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
