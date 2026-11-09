using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Tests;

/// <summary>
/// Привязка первичного параметра к точке данных устройства (источник оператора сопряжения C = sensor)
/// и изменение структуры модели во время работы.
/// </summary>
public class DataSourceTests
{
    private static readonly FixationPolicy Fixation = new(null, 0.1);

    [Fact]
    public void Source_IsNormalized_AndRequiresProtocolAndAddress()
    {
        var source = new DataSource(" Modbus ", " 12 ", " ", DataAccess.ReadWrite);

        Assert.Equal(("modbus", "12", null, true), (source.Protocol, source.Address, source.Device, source.Writable));
        Assert.Equal(new DataSource("modbus", "12", access: DataAccess.ReadWrite), source);
        Assert.Throws<ArgumentException>(() => new DataSource("", "12"));
        Assert.Throws<ArgumentException>(() => new DataSource("mqtt", " "));
    }

    [Fact]
    public void PrimaryParameter_CanBeBoundAndUnbound_SecondaryCannot()
    {
        var twin = TestTwins.Single();
        twin.AddParameter("a", Parameter.Secondary(
            new ParameterCore("q", "q", ParameterType.Real, -200, 200, 0, ""), AbsoluteMeasure.Instance, Fixation,
            new EvalCoupling(["p"], v => v["p"] * 2, "p * 2")));
        var source = new DataSource("mqtt", "plant/p");

        twin.SetSource("p", source);
        Assert.Same(source, twin.GetParameter("p").Source);
        Assert.Same(source, ((SensorCoupling)twin.GetParameter("p").Coupling.Operator).Source);

        twin.SetSource("p", null);
        Assert.Null(twin.GetParameter("p").Source);

        Assert.Throws<InvalidOperationException>(() => twin.SetSource("q", source));
        Assert.Null(twin.GetParameter("q").Source);
    }

    [Fact]
    public void ParameterWithoutSource_StillWorksAsTheoreticalModel()
    {
        var twin = TestTwins.Single(expertValue: 10);

        Assert.Null(twin.GetParameter("p").Source);
        Assert.True(twin.ApplyReading("p", 12, TestTwins.At(0)));
        Assert.Equal(2, twin.GetParameter("p").Coupling.Residual);
    }

    [Fact]
    public void AddAndRemoveParameter_KeepsQualimetricModelConsistent()
    {
        var model = new ComplexModel(TestTwins.Single(), new QualimetricModel([]));
        var extra = Parameter.Primary(new ParameterCore("x", "x", ParameterType.Real, 0, 100, 0, ""), AbsoluteMeasure.Instance, Fixation);

        model.AddParameter("a", extra, 50, new QualityCriterion("x", 5, 10));
        model.Parametric.ApplyReading("x", 70, TestTwins.At(0));
        Assert.Equal(QualityStatus.Critical, model.Evaluate().Parameters.Single(p => p.ParameterId == "x").Status);

        model.RemoveParameter("x");
        Assert.False(model.Parametric.TryGetParameter("x", out _));
        Assert.DoesNotContain(model.Parametric.Aspects[0].Parameters, p => p.Id == "x");
        Assert.False(model.Qualimetric.Criteria.ContainsKey("x"));

        // Тот же идентификатор можно добавить снова.
        model.AddParameter("a", Parameter.Primary(extra.Core, AbsoluteMeasure.Instance, Fixation), null, null);
        Assert.True(model.Parametric.TryGetParameter("x", out _));
    }

    [Fact]
    public void AddParameter_RejectsCriterionOfAnotherParameter_WithoutChangingModel()
    {
        var model = new ComplexModel(TestTwins.Single(), new QualimetricModel([]));
        var extra = Parameter.Primary(new ParameterCore("x", "x", ParameterType.Real, 0, 100, 0, ""), AbsoluteMeasure.Instance, Fixation);

        Assert.Throws<ArgumentException>(() => model.AddParameter("a", extra, null, new QualityCriterion("p", 1, 2)));
        Assert.False(model.Parametric.TryGetParameter("x", out _));
    }

    [Fact]
    public void RemoveParameter_RejectsInputOfEvalHereAndInParent()
    {
        var pump = TestTwins.Single();
        pump.AddParameter("a", Parameter.Primary(new ParameterCore("free", "free", ParameterType.Real, 0, 1, 0, ""), AbsoluteMeasure.Instance, Fixation));
        pump.AddParameter("a", Parameter.Secondary(
            new ParameterCore("double", "double", ParameterType.Real, -200, 200, 0, ""), AbsoluteMeasure.Instance, Fixation,
            new EvalCoupling(["p"], v => v["p"] * 2, "p * 2")));

        var station = new TwinObject("station", "Станция");
        station.AddChild(pump);
        station.AddAspect("a", "Аспект");
        station.AddParameter("a", Parameter.Secondary(
            new ParameterCore("total", "total", ParameterType.Real, -400, 400, 0, ""), AbsoluteMeasure.Instance, Fixation,
            new EvalCoupling(["twin/double"], v => v["twin/double"], "twin/double")));

        var own = Assert.Throws<InvalidOperationException>(() => pump.RemoveParameter("p"));
        var parent = Assert.Throws<InvalidOperationException>(() => pump.RemoveParameter("double"));

        Assert.Contains("double", own.Message);
        Assert.Contains("station/total", parent.Message);
        Assert.True(pump.TryGetParameter("p", out _));

        pump.RemoveParameter("free");
        Assert.False(pump.TryGetParameter("free", out _));
    }
}
