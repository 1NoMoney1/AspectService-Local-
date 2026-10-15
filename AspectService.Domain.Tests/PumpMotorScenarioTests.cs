using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Domain.Tests;

/// <summary>
/// Сценарии работы двигателя насоса: параметры и пороги взяты из docs/model.md.
/// </summary>
public class PumpMotorScenarioTests
{
    private static readonly DateTimeOffset T1 = PumpMotor.T0.AddSeconds(1);

    [Fact]
    public void BeforeFirstReadings_EverythingIsUnknown()
    {
        var quality = PumpMotor.CreateQualimetry().Evaluate(PumpMotor.CreateTwin());

        Assert.Equal(QualityStatus.Unknown, quality.Status);
        Assert.All(quality.Parameters, p => Assert.Equal(QualityStatus.Unknown, p.Status));
    }

    [Fact]
    public void NominalMode_IsNormal()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);

        var quality = PumpMotor.CreateQualimetry().Evaluate(twin);

        Assert.Equal(QualityStatus.Normal, quality.Status);
        Assert.Equal(12.3, twin.GetParameter("active_power").Coupling.MeasuredValue!.Value, 1);
    }

    [Fact]
    public void ColdMotor_IsNormal()
    {
        // Для температуры оценивается только превышение номинала.
        Assert.Equal(QualityStatus.Normal, StatusAfter("winding_temperature", 30));
    }

    [Theory]
    [InlineData(100, QualityStatus.Normal)]   // Δ = 20, порог не превышен
    [InlineData(105, QualityStatus.Warning)]  // Δ = 25
    [InlineData(125, QualityStatus.Critical)] // Δ = 45
    [InlineData(160, QualityStatus.Critical)] // выше класса изоляции F (155 °C)
    public void Overheating(double temperature, QualityStatus expected)
    {
        Assert.Equal(expected, StatusAfter("winding_temperature", temperature));
    }

    [Theory]
    [InlineData(2.8, QualityStatus.Normal)]
    [InlineData(3.0, QualityStatus.Warning)]
    [InlineData(4.6, QualityStatus.Critical)]
    public void Vibration(double vibration, QualityStatus expected)
    {
        Assert.Equal(expected, StatusAfter("vibration", vibration));
    }

    [Theory]
    [InlineData(25, QualityStatus.Warning)]  // ток +13.6 %, мощность +13.7 %
    [InlineData(27, QualityStatus.Critical)] // ток +22.7 %, мощность +22.8 %
    public void Overload_AffectsCurrentAndComputedPower(double current, QualityStatus expected)
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading("current", current, T1);

        var quality = PumpMotor.CreateQualimetry().Evaluate(twin);

        Assert.Equal(expected, Status(quality, "current"));
        Assert.Equal(expected, Status(quality, "active_power"));
        Assert.Equal(expected, quality.Status);
    }

    [Fact]
    public void VoltageSensorFailure_IsCritical()
    {
        Assert.Equal(QualityStatus.Critical, StatusAfter("voltage", 500));
    }

    [Fact]
    public void History_AllowsRestoringStateInThePast()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading("winding_temperature", 90, PumpMotor.T0.AddMinutes(10));

        Assert.Equal(85, twin.GetParameter("winding_temperature").ValueAt(PumpMotor.T0.AddMinutes(5))!.Value, 9);
    }

    private static QualityStatus StatusAfter(string parameterId, double value)
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading(parameterId, value, T1);

        var quality = PumpMotor.CreateQualimetry().Evaluate(twin);

        Assert.Equal(quality.Parameters.Max(p => p.Status), quality.Status);
        return Status(quality, parameterId);
    }

    private static QualityStatus Status(TwinQuality quality, string parameterId) =>
        quality.Parameters.Single(p => p.ParameterId == parameterId).Status;
}
