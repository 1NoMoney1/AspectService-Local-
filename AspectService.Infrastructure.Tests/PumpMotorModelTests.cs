using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Simulation;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

/// <summary>
/// Симулятор подключается к двойнику из pump-01.json напрямую, без MQTT: так видно, что
/// внедрённые неисправности приводят к ожидаемой квалиметрической оценке.
/// </summary>
public class PumpMotorModelTests
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void NormalOperation_StaysNormalForAnHour(int seed)
    {
        var (model, motor) = Setup(seed);

        Run(model, motor, TimeSpan.FromHours(1), quality => Assert.Equal(QualityStatus.Normal, quality.Status));
    }

    [Fact]
    public void SameSeed_GivesSameReadings()
    {
        Assert.Equal(new PumpMotorModel(7).Step(Step), new PumpMotorModel(7).Step(Step));
    }

    [Fact]
    public void PublishesAllPrimaryParametersOfTheTwin()
    {
        var twin = TwinDocumentLoader.LoadFile(PumpMotorFile).Parametric;

        var readings = new PumpMotorModel(1).Step(Step);

        var primary = twin.Aspects
            .SelectMany(a => a.Parameters.Where(p => p.Kind == ParameterKind.Primary).Select(p => (a.Id, p.Id)))
            .ToList();
        var published = readings.Select(r => (r.AspectId, r.ParameterId)).ToList();
        Assert.Subset(published.ToHashSet(), primary.ToHashSet());

        // Кроме того, контроллер выдаёт температуру подшипника, которой в описании двойника нет.
        Assert.Equal([("thermal", "bearing_temperature")], published.Except(primary));
    }

    [Fact]
    public void SpeedSetpoint_RampsSpeed_AndLoadFollowsCubeOfSpeed()
    {
        var motor = new PumpMotorModel(5) { SpeedSetpoint = 1200 };

        var first = Values(motor.Step(Step));
        Assert.Equal(1200, first["speed_setpoint"]);
        Assert.InRange(first["speed"], 1340, 1380);

        Dictionary<string, double> settled = first;
        for (var i = 0; i < 10; i++)
            settled = Values(motor.Step(Step));

        Assert.InRange(settled["speed"], 1190, 1230);
        Assert.InRange(settled["current"], 22 * Math.Pow(1200 / 1460.0, 3) * 0.95, 22 * Math.Pow(1200 / 1460.0, 3) * 1.05);
    }

    [Theory]
    [InlineData(2000, 1500)]
    [InlineData(-10, 0)]
    [InlineData(double.NaN, 1460)]
    public void SpeedSetpoint_IsLimitedByDrive(double requested, double accepted)
    {
        var motor = new PumpMotorModel(5) { SpeedSetpoint = requested };

        Assert.Equal(accepted, motor.SpeedSetpoint);
    }

    [Fact]
    public void BearingWear_HeatsBearing()
    {
        var motor = new PumpMotorModel(5);
        var nominal = Values(motor.Step(Step))["bearing_temperature"];

        motor.Fault = PumpMotorFault.BearingWear;
        Dictionary<string, double> worn = [];
        for (var i = 0; i < 300; i++)
            worn = Values(motor.Step(Step));

        Assert.InRange(nominal, 54, 56);
        Assert.True(worn["bearing_temperature"] > nominal + 4);
    }

    private static Dictionary<string, double> Values(IReadOnlyList<SimulatedReading> readings) =>
        readings.ToDictionary(r => r.ParameterId, r => r.Value);

    [Fact]
    public void Overload_IsCriticalForCurrentAndComputedPower()
    {
        var (model, motor) = Setup();
        motor.Fault = PumpMotorFault.Overload;

        var quality = Run(model, motor, TimeSpan.FromSeconds(10));

        Assert.Equal(QualityStatus.Critical, Status(quality, "current"));
        Assert.Equal(QualityStatus.Critical, Status(quality, "active_power"));
    }

    [Fact]
    public void Overload_HeatsWindingToWarningLevel()
    {
        var (model, motor) = Setup();
        motor.Fault = PumpMotorFault.Overload;

        var quality = Run(model, motor, TimeSpan.FromMinutes(10));

        Assert.Equal(QualityStatus.Warning, Status(quality, "winding_temperature"));
    }

    [Fact]
    public void CoolingFailure_OverheatsWinding()
    {
        var (model, motor) = Setup();
        motor.Fault = PumpMotorFault.CoolingFailure;

        var quality = Run(model, motor, TimeSpan.FromMinutes(10));

        Assert.Equal(QualityStatus.Critical, Status(quality, "winding_temperature"));
        Assert.Equal(QualityStatus.Normal, Status(quality, "current"));
    }

    [Fact]
    public void BearingWear_GrowsFromWarningToCritical()
    {
        var (model, motor) = Setup();
        motor.Fault = PumpMotorFault.BearingWear;

        Assert.Equal(QualityStatus.Warning, Status(Run(model, motor, TimeSpan.FromSeconds(150)), "vibration"));
        Assert.Equal(QualityStatus.Critical, Status(Run(model, motor, TimeSpan.FromSeconds(150)), "vibration"));

        motor.Fault = PumpMotorFault.None;
        Assert.Equal(QualityStatus.Normal, Status(Run(model, motor, Step), "vibration"));
    }

    [Fact]
    public void VoltageSensorFailure_IsOutsideDomain()
    {
        var (model, motor) = Setup();
        motor.Fault = PumpMotorFault.VoltageSensorFailure;

        var quality = Run(model, motor, Step);

        var voltage = quality.Parameters.Single(p => p.ParameterId == "voltage");
        Assert.Equal(QualityStatus.Critical, voltage.Status);
        Assert.Contains("вне области определения", voltage.Reason);
    }

    private static (ComplexModel Model, PumpMotorModel Motor) Setup(int seed = 42) =>
        (TwinDocumentLoader.LoadFile(PumpMotorFile), new PumpMotorModel(seed));

    /// <summary>Подаёт показания симулятора в двойник каждую секунду и возвращает итоговую оценку.</summary>
    private static TwinQuality Run(ComplexModel model, PumpMotorModel motor, TimeSpan duration, Action<TwinQuality>? afterEachStep = null)
    {
        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += Step)
        {
            var readings = motor.Step(Step);
            var timestamp = T0 + motor.Elapsed;
            // Как адаптер протокола: в двойник попадают только точки данных, к которым привязаны его параметры.
            foreach (var reading in readings.Where(r => model.Parametric.TryGetParameter(r.ParameterId, out _)))
                model.Parametric.ApplyReading(reading.ParameterId, reading.Value, timestamp);

            afterEachStep?.Invoke(model.Evaluate());
        }

        return model.Evaluate();
    }

    private static QualityStatus Status(TwinQuality quality, string parameterId) =>
        quality.Parameters.Single(p => p.ParameterId == parameterId).Status;
}
