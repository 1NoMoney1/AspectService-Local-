using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.Domain.Tests;

public class ComplexModelTests
{
    [Fact]
    public void Constructor_RejectsCriteriaForUnknownParameters()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new ComplexModel(PumpMotor.CreateTwin(), new QualimetricModel([new QualityCriterion("missing", 1, 2)])));

        Assert.Contains("missing", error.Message);
    }

    [Fact]
    public void SetCriterion_ReplacesThresholds()
    {
        var model = new ComplexModel(PumpMotor.CreateTwin(), PumpMotor.CreateQualimetry());
        PumpMotor.ApplyNominal(model.Parametric, PumpMotor.T0);
        model.Parametric.ApplyReading("speed", 1440, PumpMotor.T0.AddSeconds(1));
        Assert.Equal(QualityStatus.Normal, Status(model, "speed"));

        model.SetCriterion(new QualityCriterion("speed", 0.5, 1));

        Assert.Equal(QualityStatus.Critical, Status(model, "speed"));
    }

    [Fact]
    public void RemoveCriterion_LeavesOnlyDomainCheck()
    {
        var model = new ComplexModel(PumpMotor.CreateTwin(), PumpMotor.CreateQualimetry());
        PumpMotor.ApplyNominal(model.Parametric, PumpMotor.T0);
        model.Parametric.ApplyReading("winding_temperature", 130, PumpMotor.T0.AddSeconds(1));
        Assert.Equal(QualityStatus.Critical, Status(model, "winding_temperature"));

        Assert.True(model.RemoveCriterion("winding_temperature"));
        Assert.False(model.RemoveCriterion("winding_temperature"));

        Assert.Equal(QualityStatus.Normal, Status(model, "winding_temperature"));
    }

    [Fact]
    public void CriterionChanges_RequireExistingParameter()
    {
        var model = new ComplexModel(PumpMotor.CreateTwin(), PumpMotor.CreateQualimetry());

        Assert.Throws<KeyNotFoundException>(() => model.SetCriterion(new QualityCriterion("missing", 1, 2)));
        Assert.Throws<KeyNotFoundException>(() => model.RemoveCriterion("missing"));
    }

    private static QualityStatus Status(ComplexModel model, string parameterId) =>
        model.Evaluate().Parameters.Single(p => p.ParameterId == parameterId).Status;
}
