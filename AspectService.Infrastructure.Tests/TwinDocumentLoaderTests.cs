using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

public class TwinDocumentLoaderTests
{
    [Fact]
    public void PumpMotor_MatchesDocumentation()
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var twin = model.Parametric;

        Assert.Equal("pump-01", model.Id);
        Assert.Equal(new[] { "electrical", "thermal", "mechanical" }, twin.Aspects.Select(a => a.Id));
        Assert.Equal(
            new[] { "voltage", "current", "power_factor", "active_power", "winding_temperature", "speed", "vibration" },
            twin.Parameters.Select(p => p.Id));
        Assert.Equal(7, model.Qualimetric.Criteria.Count);

        var voltage = twin.GetParameter("voltage");
        Assert.Equal(380, voltage.Coupling.ExpertValue);
        Assert.Same(RelativeMeasure.Instance, voltage.Coupling.Measure);
        Assert.Equal(TimeSpan.FromSeconds(10), voltage.Temporal.Policy.Interval);
        Assert.Equal(2, voltage.Temporal.Policy.DeltaMin);

        var power = twin.GetParameter("active_power");
        Assert.Equal(ParameterKind.Secondary, power.Kind);
        Assert.Equal(new[] { "voltage", "current", "power_factor" }, ((EvalCoupling)power.Coupling.Operator).Inputs);

        Assert.Equal(ThresholdDirection.Upper, model.Qualimetric.Criteria["winding_temperature"].Direction);
        Assert.Equal(155, twin.GetParameter("winding_temperature").Core.Max);
    }

    [Fact]
    public void PumpMotor_NominalReadingsAreNormal()
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var twin = model.Parametric;

        twin.ApplyReading("voltage", 380, T0);
        twin.ApplyReading("current", 22, T0);
        twin.ApplyReading("power_factor", 0.85, T0);
        twin.ApplyReading("winding_temperature", 80, T0);
        twin.ApplyReading("speed", 1460, T0);
        twin.ApplyReading("vibration", 1.8, T0);

        Assert.Equal(QualityStatus.Normal, model.Evaluate().Status);
        Assert.Equal(12.3, twin.GetParameter("active_power").Coupling.MeasuredValue!.Value, 1);
    }

    [Fact]
    public void LoadDirectory_LoadsAllFiles()
    {
        Assert.Contains(TwinDocumentLoader.LoadDirectory(TwinsDirectory), m => m.Id == "pump-01");
    }

    [Fact]
    public void LoadDirectory_ReportsMissingDirectory()
    {
        Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.LoadDirectory(Path.Combine(TwinsDirectory, "missing")));
    }

    [Theory]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «x»", "measure")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "measure": "squared", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «x»", "squared")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "measure": "absolute" } ] } ] }""",
        "параметр «x»", "fixation")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "max": 1, "measure": "absolute", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «x»", "min")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "expert": 5, "measure": "absolute", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «x»", "Экспертное значение")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "p", "min": 0, "max": 1, "measure": "absolute", "eval": "x * 2", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «p»", "x")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "p", "min": 0, "max": 1, "measure": "absolute", "eval": "(1 +", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "параметр «p»", "формуле")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "measure": "absolute", "fixation": { "deltaMin": 0.1 }, "quality": { "warning": 2, "critical": 1 } } ] } ] }""",
        "параметр «x»", "Критический порог")]
    [InlineData("""{ "aspects": [] }""", "test.json", "id")]
    [InlineData("""{ "id": "t", "aspects": [ { "id": "a" }, { "id": "a" } ] }""", "test.json", "«a» уже существует")]
    [InlineData("""{ "id": "t", """, "test.json", "некорректный JSON")]
    public void Load_ReportsWhereTheErrorIs(string json, string expectedContext, string expectedDetail)
    {
        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.Load(json, "test.json"));

        Assert.StartsWith("test.json", error.Message);
        Assert.Contains(expectedContext, error.Message);
        Assert.Contains(expectedDetail, error.Message);
    }

    [Fact]
    public void Load_AcceptsEnumValuesInAnyCase()
    {
        const string json = """
            {
              "id": "t",
              "aspects": [ { "id": "a", "parameters": [
                { "id": "x", "type": "Integer", "min": 0, "max": 10, "measure": "Absolute", "expert": 5,
                  "fixation": { "interval": "00:01:00" }, "quality": { "warning": 1, "critical": 2, "direction": "LOWER" } }
              ] } ]
            }
            """;

        var model = TwinDocumentLoader.Load(json);

        var parameter = model.Parametric.GetParameter("x");
        Assert.Equal(ParameterType.Integer, parameter.Core.Type);
        Assert.Equal(TimeSpan.FromMinutes(1), parameter.Temporal.Policy.Interval);
        Assert.Equal(ThresholdDirection.Lower, model.Qualimetric.Criteria["x"].Direction);
    }
}
