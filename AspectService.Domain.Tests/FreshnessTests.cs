using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Tests;

/// <summary>
/// Актуальность данных: значение, которое давно не обновлялось (связь с устройством потеряна), нельзя
/// выдавать за текущее состояние объекта.
/// </summary>
public class FreshnessTests
{
    private static readonly FixationPolicy Fixation = new(TimeSpan.FromSeconds(10), 0.1);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);

    [Fact]
    public void StaleValue_IsUnknown_EvenIfLastValueWasNormal()
    {
        var model = new ComplexModel(TestTwins.Single(expertValue: 10), new QualimetricModel([new QualityCriterion("p", 1, 2)]));
        model.Parametric.ApplyReading("p", 10, TestTwins.At(0));

        Assert.Equal(QualityStatus.Normal, model.Evaluate(new Freshness(TestTwins.At(15), StaleAfter)).Status);

        var stale = model.Evaluate(new Freshness(TestTwins.At(40), StaleAfter));
        Assert.Equal(QualityStatus.Unknown, stale.Status);
        Assert.Equal("данные устарели: нет обновления 40 с", stale.Parameters.Single().Reason);

        // Без проверки актуальности оценка прежняя: модель можно использовать и без объекта.
        Assert.Equal(QualityStatus.Normal, model.Evaluate().Status);
    }

    [Fact]
    public void FixationTimer_DoesNotMakeSilentParameterFresh()
    {
        var model = new ComplexModel(TestTwins.Single(Fixation, expertValue: 10), new QualimetricModel([]));
        model.Parametric.ApplyReading("p", 10, TestTwins.At(0));

        // Таймер фиксирует последнее значение в истории, но это не новое измерение.
        Assert.Equal(1, model.Parametric.Tick(TestTwins.At(30)));

        Assert.Equal(TestTwins.At(0), model.Parametric.DataTimestamp("p"));
        Assert.Equal(QualityStatus.Unknown, model.Evaluate(new Freshness(TestTwins.At(31), StaleAfter)).Status);
    }

    [Fact]
    public void ComputedParameter_IsAsFreshAsItsOldestInput_IncludingSubsystems()
    {
        var pump = new TwinObject("pump", "Насос");
        pump.AddAspect("a", "Аспект");
        pump.AddParameter("a", Primary("u"));
        pump.AddParameter("a", Primary("i"));
        pump.AddParameter("a", Parameter.Secondary(
            Core("power"), AbsoluteMeasure.Instance, Fixation, new EvalCoupling(["u", "i"], v => v["u"] * v["i"], "u * i")));

        var station = new TwinObject("station", "Станция");
        station.AddChild(pump);
        station.AddAspect("a", "Аспект");
        station.AddParameter("a", Parameter.Secondary(
            Core("total"), AbsoluteMeasure.Instance, Fixation, new EvalCoupling(["pump/power"], v => v["pump/power"], "sum(sub.power)")));
        var pumpModel = new ComplexModel(pump, new QualimetricModel([]));
        var model = new ComplexModel(station, new QualimetricModel([]), [pumpModel]);

        Assert.Null(station.DataTimestamp("total"));

        // Напряжение продолжает приходить и пересчитывает мощность, а датчик тока замолчал.
        pump.ApplyReading("i", 2, TestTwins.At(0));
        pump.ApplyReading("u", 10, TestTwins.At(0));
        pump.ApplyReading("u", 11, TestTwins.At(30));

        Assert.Equal(22, station.GetParameter("total").Coupling.MeasuredValue);
        Assert.Equal(TestTwins.At(30), station.GetParameter("total").Temporal.Current!.Value.Timestamp);
        Assert.Equal(TestTwins.At(0), pump.DataTimestamp("power"));
        Assert.Equal(TestTwins.At(0), station.DataTimestamp("total"));

        var quality = model.Evaluate(new Freshness(TestTwins.At(31), StaleAfter));
        var pumpQuality = quality.Subsystems.Single();
        Assert.Equal(QualityStatus.Normal, pumpQuality.Parameters.Single(p => p.ParameterId == "u").Status);
        Assert.Equal(QualityStatus.Unknown, pumpQuality.Parameters.Single(p => p.ParameterId == "i").Status);
        Assert.Equal(QualityStatus.Unknown, pumpQuality.Parameters.Single(p => p.ParameterId == "power").Status);
        Assert.Equal(QualityStatus.Unknown, quality.Parameters.Single().Status);
        Assert.Equal(QualityStatus.Unknown, quality.Status);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a b")]
    [InlineData("a+b")]
    [InlineData("#")]
    [InlineData("9lives")]
    [InlineData("a.b")]
    public void ParameterId_MustBeSafeForTopicsFilesAndUrls(string id)
    {
        Assert.False(ParameterCore.IsValidId(id));
        Assert.Throws<ArgumentException>(() => Core(id));
    }

    [Theory]
    [InlineData("speed_setpoint")]
    [InlineData("_internal")]
    [InlineData("t-1")]
    [InlineData("температура")]
    public void ParameterId_AllowsLettersDigitsUnderscoreAndHyphen(string id)
    {
        Assert.Equal(id, Core(id).Id);
    }

    [Fact]
    public void ParameterId_IsLimitedInLength()
    {
        Assert.True(ParameterCore.IsValidId(new string('a', ParameterCore.MaxIdLength)));
        Assert.False(ParameterCore.IsValidId(new string('a', ParameterCore.MaxIdLength + 1)));
    }

    private static Parameter Primary(string id) => Parameter.Primary(Core(id), AbsoluteMeasure.Instance, Fixation);

    private static ParameterCore Core(string id) => new(id, id, ParameterType.Real, -1000, 1000, 0, "");
}
