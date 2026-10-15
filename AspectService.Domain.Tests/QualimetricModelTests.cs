using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using static AspectService.Domain.Tests.TestTwins;

namespace AspectService.Domain.Tests;

public class QualimetricModelTests
{
    [Fact]
    public void Constructor_RejectsDuplicateCriteria()
    {
        Assert.Throws<ArgumentException>(() => new QualimetricModel(
        [
            new QualityCriterion(ParameterId, 1, 2),
            new QualityCriterion(ParameterId, 3, 4),
        ]));
    }

    [Fact]
    public void Criterion_RejectsInvalidThresholds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new QualityCriterion(ParameterId, -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QualityCriterion(ParameterId, 3, 2));
    }

    [Fact]
    public void NoMeasurement_IsUnknown()
    {
        var quality = Model(1, 2).Evaluate(Single(expertValue: 10).GetParameter(ParameterId));

        Assert.Equal(QualityStatus.Unknown, quality.Status);
    }

    [Fact]
    public void NoExpertValue_IsUnknown()
    {
        var twin = Single();
        twin.ApplyReading(ParameterId, 10, At(0));

        Assert.Equal(QualityStatus.Unknown, Model(1, 2).Evaluate(twin.GetParameter(ParameterId)).Status);
    }

    [Fact]
    public void RelativeMeasureWithZeroExpert_IsUnknown()
    {
        var twin = Single(measure: RelativeMeasure.Instance, expertValue: 0);
        twin.ApplyReading(ParameterId, 10, At(0));

        Assert.Equal(QualityStatus.Unknown, Model(1, 2).Evaluate(twin.GetParameter(ParameterId)).Status);
    }

    [Fact]
    public void ValueOutsideDomain_IsCriticalEvenWithoutCriterion()
    {
        var twin = Single(max: 100, expertValue: 50);
        twin.ApplyReading(ParameterId, 150, At(0));

        var quality = new QualimetricModel([]).Evaluate(twin.GetParameter(ParameterId));

        Assert.Equal(QualityStatus.Critical, quality.Status);
        Assert.Contains("вне области определения", quality.Reason);
    }

    [Fact]
    public void NoCriterion_ValueInsideDomain_IsNormal()
    {
        var twin = Single(expertValue: 50);
        twin.ApplyReading(ParameterId, 99, At(0));

        Assert.Equal(QualityStatus.Normal, new QualimetricModel([]).Evaluate(twin.GetParameter(ParameterId)).Status);
    }

    [Theory]
    [InlineData(12, QualityStatus.Normal)]    // |Δ| = 2, порог не превышен (строгое неравенство)
    [InlineData(12.5, QualityStatus.Warning)] // |Δ| = 2.5
    [InlineData(14, QualityStatus.Warning)]   // |Δ| = 4
    [InlineData(14.5, QualityStatus.Critical)]
    [InlineData(5, QualityStatus.Critical)]   // |Δ| = 5, отклонение вниз
    public void Both_ComparesAbsoluteResidual(double measured, QualityStatus expected)
    {
        Assert.Equal(expected, Evaluate(measured, ThresholdDirection.Both));
    }

    [Theory]
    [InlineData(14.5, QualityStatus.Critical)]
    [InlineData(0, QualityStatus.Normal)]
    public void Upper_IgnoresDeviationBelowExpert(double measured, QualityStatus expected)
    {
        Assert.Equal(expected, Evaluate(measured, ThresholdDirection.Upper));
    }

    [Theory]
    [InlineData(20, QualityStatus.Normal)]
    [InlineData(7, QualityStatus.Warning)]
    public void Lower_IgnoresDeviationAboveExpert(double measured, QualityStatus expected)
    {
        Assert.Equal(expected, Evaluate(measured, ThresholdDirection.Lower));
    }

    [Fact]
    public void Reason_ShowsDeviationInMeasureUnits()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading("winding_temperature", 125, PumpMotor.T0.AddSeconds(1));
        twin.ApplyReading("current", 25, PumpMotor.T0.AddSeconds(1));

        var model = PumpMotor.CreateQualimetry();

        Assert.Equal("отклонение 45 °C > критического порога 40 °C",
            model.Evaluate(twin.GetParameter("winding_temperature")).Reason);
        Assert.Equal("отклонение 13.636 % > порога предупреждения 10 %",
            model.Evaluate(twin.GetParameter("current")).Reason);
    }

    [Fact]
    public void TwinStatus_IsWorstParameterStatus()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading("vibration", 3.0, PumpMotor.T0.AddSeconds(1));

        var quality = PumpMotor.CreateQualimetry().Evaluate(twin);

        Assert.Equal(QualityStatus.Warning, quality.Status);
        Assert.Equal(7, quality.Parameters.Count);
    }

    [Fact]
    public void TwinWithoutParameters_IsUnknown()
    {
        var quality = new QualimetricModel([]).Evaluate(new TwinObject("twin", "Объект"));

        Assert.Equal(QualityStatus.Unknown, quality.Status);
    }

    private static QualimetricModel Model(double warning, double critical, ThresholdDirection direction = ThresholdDirection.Both) =>
        new([new QualityCriterion(ParameterId, warning, critical, direction)]);

    /// <summary>ve = 10, абсолютная мера, пороги: предупреждение 2, критично 4.</summary>
    private static QualityStatus Evaluate(double measured, ThresholdDirection direction)
    {
        var twin = Single(expertValue: 10);
        twin.ApplyReading(ParameterId, measured, At(0));
        return Model(2, 4, direction).Evaluate(twin.GetParameter(ParameterId)).Status;
    }
}
