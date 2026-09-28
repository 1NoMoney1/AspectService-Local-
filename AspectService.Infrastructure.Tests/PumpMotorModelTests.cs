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
            .SelectMany(a => a.Parameters.Where(p => p.Kind == ParameterKind.Primary).Select(p => (a.Id, p.Id)));
        Assert.Equal(primary.Order(), readings.Select(r => (r.AspectId, r.ParameterId)).Order());
    }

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
            foreach (var reading in readings)
                model.Parametric.ApplyReading(reading.ParameterId, reading.Value, timestamp);

            afterEachStep?.Invoke(model.Evaluate());
        }

        return model.Evaluate();
    }

    private static QualityStatus Status(TwinQuality quality, string parameterId) =>
        quality.Parameters.Single(p => p.ParameterId == parameterId).Status;
}
