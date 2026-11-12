namespace AspectService.Infrastructure.Simulation;

/// <summary>Показание одного датчика симулятора.</summary>
public readonly record struct SimulatedReading(string AspectId, string ParameterId, double Value);

/// <summary>
/// Упрощённая модель асинхронного двигателя насоса 11 кВт с преобразователем частоты (docs/model.md).
/// Показания = медленные колебания режима + шум датчиков; температура обмотки меняется
/// инерционно (апериодическое звено с постоянной времени 120 с). Частоту вращения задаёт уставка
/// <see cref="SpeedSetpoint"/>: преобразователь меняет скорость с темпом 100 об/мин в секунду, а нагрузка
/// центробежного насоса пропорциональна кубу скорости (законы подобия).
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
    private const double SpeedRampRate = 100;
    private const double BaseBearingTemperature = 40;
    private const double NominalBearingHeating = 15;
    private const double WearBearingHeating = 2;

    /// <summary>Номинальная частота вращения, об/мин: уставка по умолчанию.</summary>
    public const double NominalSpeed = SynchronousSpeed - NominalSlip;

    /// <summary>Наибольшая уставка частоты вращения, об/мин.</summary>
    public const double MaxSpeedSetpoint = SynchronousSpeed;

    private readonly Random _random;
    private double _time;
    private double _temperature = BaseTemperature + NominalHeating;
    private double _wear;
    private double _speedSetpoint = NominalSpeed;
    private double _speedReference = NominalSpeed;

    public PumpMotorModel(int? seed = null)
    {
        _random = seed is { } s ? new Random(s) : new Random();
    }

    public PumpMotorFault Fault { get; set; }

    /// <summary>Уставка частоты вращения, об/мин; ограничивается диапазоном [0; <see cref="MaxSpeedSetpoint"/>].</summary>
    public double SpeedSetpoint
    {
        get => _speedSetpoint;
        set => _speedSetpoint = double.IsFinite(value) ? Math.Clamp(value, 0, MaxSpeedSetpoint) : _speedSetpoint;
    }

    /// <summary>Время, прошедшее с начала моделирования.</summary>
    public TimeSpan Elapsed => TimeSpan.FromSeconds(_time);

    /// <summary>Продвигает модель на <paramref name="step"/> и возвращает показания датчиков.</summary>
    public IReadOnlyList<SimulatedReading> Step(TimeSpan step)
    {
        var dt = step.TotalSeconds;
        _time += dt;

        // Преобразователь частоты плавно выводит скорость на уставку.
        var ramp = SpeedRampRate * dt;
        _speedReference += Math.Clamp(_speedSetpoint - _speedReference, -ramp, ramp);
        var relativeSpeed = _speedReference / NominalSpeed;

        // Нагрузка на валу медленно колеблется в пределах ±3 % от номинальной и растёт с кубом скорости.
        var load = Math.Pow(relativeSpeed, 3) * (1 + 0.03 * Math.Sin(2 * Math.PI * _time / 120));
        if (Fault == PumpMotorFault.Overload)
            load *= OverloadFactor;

        var voltage = NominalVoltage + 3 * Math.Sin(2 * Math.PI * _time / 300);
        var current = NominalCurrent * load;
        var powerFactor = NominalPowerFactor;
        var speed = Math.Max(0, SynchronousSpeed * relativeSpeed - NominalSlip * load);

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
            // Уставка - не измерение, а значение, принятое преобразователем: без шума.
            new("mechanical", "speed_setpoint", _speedSetpoint),
            // Датчик, который есть у контроллера, но не описан в двойнике: его можно привязать к новому параметру.
            new("thermal", "bearing_temperature", BaseBearingTemperature + NominalBearingHeating * load + WearBearingHeating * _wear + Noise(0.1)),
        ];
    }

    /// <summary>Нормально распределённый шум (преобразование Бокса-Мюллера).</summary>
    private double Noise(double sigma)
    {
        var u1 = 1 - _random.NextDouble();
        var u2 = _random.NextDouble();
        return sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
