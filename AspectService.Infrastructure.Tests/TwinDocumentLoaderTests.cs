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
            new[] { "voltage", "current", "power_factor", "active_power", "winding_temperature", "speed", "vibration", "speed_setpoint" },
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
        twin.ApplyReading("speed_setpoint", 1460, T0);

        Assert.Equal(QualityStatus.Normal, model.Evaluate().Status);
        Assert.Equal(12.3, twin.GetParameter("active_power").Coupling.MeasuredValue!.Value, 1);
    }

    [Fact]
    public void LoadDirectory_BuildsStationWithPumps()
    {
        var models = TwinDocumentLoader.LoadDirectory(TwinsDirectory);

        Assert.Equal(new[] { "pump-01", "pump-02", "station-01" }, models.Select(m => m.Id));
        var station = models.Single(m => m.Id == "station-01");
        Assert.Equal(new[] { "pump-01", "pump-02" }, station.Subsystems.Select(s => s.Id));
        Assert.All(station.Subsystems, pump => Assert.Same(station.Parametric, pump.Parametric.Parent));

        var total = (EvalCoupling)station.Parametric.GetParameter("total_power").Coupling.Operator;
        Assert.Equal(new[] { "pump-01/active_power", "pump-02/active_power" }, total.Inputs);
    }

    [Fact]
    public void Station_ComputesParametersFromPumps()
    {
        var models = TwinDocumentLoader.LoadDirectory(TwinsDirectory).ToDictionary(m => m.Id);
        foreach (var pump in new[] { "pump-01", "pump-02" })
        {
            var twin = models[pump].Parametric;
            twin.ApplyReading("voltage", 380, T0);
            twin.ApplyReading("current", 22, T0);
            twin.ApplyReading("power_factor", 0.85, T0);
            twin.ApplyReading("winding_temperature", pump == "pump-01" ? 80 : 90, T0);
            twin.ApplyReading("speed", 1460, T0);
            twin.ApplyReading("vibration", pump == "pump-01" ? 1.8 : 2.2, T0);
            twin.ApplyReading("speed_setpoint", 1460, T0);
        }

        var station = models["station-01"];
        Assert.Equal(24.6, station.Parametric.GetParameter("total_power").Coupling.MeasuredValue!.Value, 1);
        Assert.Equal(90, station.Parametric.GetParameter("max_winding_temperature").Coupling.MeasuredValue);
        Assert.Equal(2.0, station.Parametric.GetParameter("avg_vibration").Coupling.MeasuredValue!.Value, 9);
        Assert.Equal(QualityStatus.Normal, station.Evaluate().Status);
    }

    [Fact]
    public void LoadDirectory_ForStationNode_BuildsPumpsAsReplicas()
    {
        var models = TwinDocumentLoader.LoadDirectory(TwinsDirectory, ["station-01"]).ToDictionary(m => m.Id);

        Assert.Equal(new[] { "pump-01", "pump-02", "station-01" }, models.Keys);
        var station = models["station-01"];
        Assert.Equal(ParameterKind.Secondary, station.Parametric.GetParameter("total_power").Kind);

        // Реплика: те же параметры, ve и критерии, но формулы не вычисляются - значения приходят от узла насоса.
        var replica = models["pump-01"];
        Assert.All(replica.Parametric.Parameters, p => Assert.Equal(ParameterKind.Primary, p.Kind));
        Assert.Equal(12.3, replica.Parametric.GetParameter("active_power").Coupling.ExpertValue);
        Assert.Equal(7, replica.Qualimetric.Criteria.Count);
        Assert.Same(station.Parametric, replica.Parametric.Parent);

        // Значения, вычисленные узлами насосов, пересчитывают станцию на её узле.
        models["pump-01"].Parametric.ApplyReading("active_power", 12, T0);
        models["pump-02"].Parametric.ApplyReading("active_power", 13, T0);
        Assert.Equal(25, station.Parametric.GetParameter("total_power").Coupling.MeasuredValue!.Value, 9);
    }

    [Fact]
    public void LoadDirectory_ForPumpNode_SkipsUnrelatedTwins()
    {
        var pump = Assert.Single(TwinDocumentLoader.LoadDirectory(TwinsDirectory, ["pump-01"]));

        Assert.Equal("pump-01", pump.Id);
        Assert.Null(pump.Parametric.Parent);
        Assert.Equal(ParameterKind.Secondary, pump.Parametric.GetParameter("active_power").Kind);
    }

    [Fact]
    public void LoadDirectory_ReportsUnknownOwnedTwin()
    {
        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.LoadDirectory(TwinsDirectory, ["pump-09"]));
        Assert.Contains("«pump-09»", error.Message);
    }

    [Theory]
    [InlineData("""{ "id": "s", "subsystems": [ "missing" ] }""", "подсистема «missing» не описана")]
    [InlineData("""{ "id": "s", "subsystems": [ "s" ] }""", "циклическая ссылка")]
    [InlineData("""{ "id": "s", "subsystems": [ "p", "p" ] }""", "указана дважды")]
    [InlineData("""{ "id": "s", "aspects": [ { "id": "a", "parameters": [ { "id": "t", "min": 0, "max": 1, "measure": "absolute", "eval": "sum(sub.x)", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "нет подсистем")]
    [InlineData("""{ "id": "s", "subsystems": [ "p" ], "aspects": [ { "id": "a", "parameters": [ { "id": "t", "min": 0, "max": 1, "measure": "absolute", "eval": "sum(sub.missing)", "fixation": { "deltaMin": 0.1 } } ] } ] }""",
        "p/missing")]
    public void LoadAll_ReportsHierarchyErrors(string station, string expected)
    {
        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.LoadAll(
        [
            ("p.json", """{ "id": "p" }"""),
            ("s.json", station),
        ]));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void LoadAll_RejectsSubsystemWithTwoParents()
    {
        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.LoadAll(
        [
            ("p.json", """{ "id": "p" }"""),
            ("a.json", """{ "id": "a", "subsystems": [ "p" ] }"""),
            ("b.json", """{ "id": "b", "subsystems": [ "p" ] }"""),
        ]));

        Assert.Contains("уже входит", error.Message);
    }

    [Fact]
    public void Load_RejectsSubsystemsWithoutTheirDescriptions()
    {
        Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.Load("""{ "id": "s", "subsystems": [ "p" ] }"""));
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
    public void PumpMotor_PrimaryParametersAreBoundToDataPointsOfDevice()
    {
        var twin = TwinDocumentLoader.LoadFile(PumpMotorFile).Parametric;

        var voltage = twin.GetParameter("voltage").Source!;
        Assert.Equal(("mqtt", "aspect/devices/pump-01/electrical/voltage", DataAccess.Read), (voltage.Protocol, voltage.Address, voltage.Access));
        Assert.True(twin.GetParameter("speed_setpoint").Source!.Writable);
        Assert.Null(twin.GetParameter("active_power").Source);
        Assert.All(twin.Parameters.Where(p => p.Kind == ParameterKind.Primary), p => Assert.NotNull(p.Source));
    }

    [Fact]
    public void LoadDirectory_ForStationNode_BuildsReplicasWithoutSources()
    {
        var models = TwinDocumentLoader.LoadDirectory(TwinsDirectory, ["station-01"]).ToDictionary(m => m.Id);

        // Значения реплики приходят от узла-владельца, а не от устройства.
        Assert.All(models["pump-02"].Parametric.Parameters, p => Assert.Null(p.Source));
    }

    [Theory]
    [InlineData("""{ "protocol": "opcua", "address": "ns=2;s=Pump01.Speed" }""", "протокол «opcua» не поддерживается")]
    [InlineData("""{ "protocol": "modbus", "address": "HR8" }""", "не подходит для Modbus")]
    [InlineData("""{ "protocol": "mqtt", "address": "aspect/devices/+/speed" }""", "не подходит для MQTT")]
    [InlineData("""{ "protocol": "modbus" }""", "source.address")]
    [InlineData("""{ "protocol": "modbus", "address": "8", "format": "double" }""", "формат «double» не подходит для Modbus")]
    [InlineData("""{ "protocol": "modbus", "address": "65535" }""", "выходит за последний регистр")]
    [InlineData("""{ "protocol": "mqtt", "address": "plant/x", "format": "int16" }""", "формат не задаётся")]
    [InlineData("""{ "protocol": "modbus", "address": "8", "scale": 0 }""", "Масштаб")]
    public void Load_ReportsInvalidSource(string source, string expected)
    {
        var json = $$"""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "min": 0, "max": 1, "measure": "absolute", "fixation": { "deltaMin": 0.1 }, "source": {{source}} } ] } ] }""";

        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.Load(json, "test.json"));

        Assert.Contains("параметр «x»", error.Message);
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("integer", null, false)]
    [InlineData("boolean", "float32", false)]
    [InlineData("integer", "int16", true)]
    [InlineData("boolean", "uint16", true)]
    [InlineData("real", "int32", true)]
    public void Load_RequiresIntegerFormatForIntegerParameter(string type, string? format, bool valid)
    {
        var formatField = format is null ? "" : $", \"format\": \"{format}\"";
        var json = $$"""{ "id": "t", "aspects": [ { "id": "a", "parameters": [ { "id": "x", "type": "{{type}}", "min": 0, "max": 1, "measure": "absolute", "fixation": { "deltaMin": 0.1 }, "source": { "protocol": "modbus", "address": "8"{{formatField}} } } ] } ] }""";

        if (valid)
        {
            Assert.Equal(format, TwinDocumentLoader.Load(json).Parametric.GetParameter("x").Source!.Format);
            return;
        }

        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.Load(json, "test.json"));
        Assert.Contains("нужен целочисленный формат", error.Message);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a b")]
    [InlineData("a+#")]
    [InlineData("1st")]
    [InlineData("a.b")]
    public void AddParameter_RejectsIdUnsafeForTopicsFilesAndUrls(string id)
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var definition = new ParameterDefinition("thermal", new ParameterDocument
        {
            Id = id, Min = 0, Max = 1, Measure = "absolute", Fixation = new FixationDocument { DeltaMin = 0.1 },
        });

        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.AddParameter(model, definition));

        Assert.Contains("некорректен", error.Message);
    }

    [Fact]
    public void Load_RejectsSourceOfComputedParameter()
    {
        const string json = """
            { "id": "t", "aspects": [ { "id": "a", "parameters": [
              { "id": "x", "min": 0, "max": 1, "measure": "absolute", "fixation": { "deltaMin": 0.1 } },
              { "id": "y", "min": 0, "max": 2, "measure": "absolute", "fixation": { "deltaMin": 0.1 }, "eval": "x * 2",
                "source": { "protocol": "modbus", "address": "0" } }
            ] } ] }
            """;

        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.Load(json, "test.json"));

        Assert.Contains("параметр «y»", error.Message);
        Assert.Contains("Eval", error.Message);
    }

    [Fact]
    public void AddParameter_AddsDescribedParameterWithSourceAndCriterion()
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var definition = new ParameterDefinition("thermal", new ParameterDocument
        {
            Id = "bearing_temperature",
            Name = "Температура подшипника",
            Min = -40,
            Max = 150,
            Dimension = "°C",
            Expert = 60,
            Measure = "absolute",
            Fixation = new FixationDocument { Interval = TimeSpan.FromSeconds(10), DeltaMin = 0.5 },
            Quality = new QualityDocument { Warning = 15, Critical = 30, Direction = ThresholdDirection.Upper },
            Source = new SourceDocument { Protocol = "mqtt", Address = "aspect/devices/pump-01/thermal/bearing_temperature" },
        });

        var parameter = TwinDocumentLoader.AddParameter(model, definition);
        model.Parametric.ApplyReading("bearing_temperature", 95, T0);

        Assert.Same(parameter, model.Parametric.Aspects.Single(a => a.Id == "thermal").Parameters[^1]);
        Assert.Equal("aspect/devices/pump-01/thermal/bearing_temperature", parameter.Source!.Address);
        Assert.Equal(QualityStatus.Critical, model.Qualimetric.Evaluate(parameter).Status);
    }

    [Fact]
    public void AddParameter_CanComputeFromExistingParameters()
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var definition = new ParameterDefinition("electrical", new ParameterDocument
        {
            Id = "apparent_power", Min = 0, Max = 50, Measure = "absolute", Eval = "sqrt(3) * voltage * current / 1000",
            Fixation = new FixationDocument { DeltaMin = 0.1 },
        });

        TwinDocumentLoader.AddParameter(model, definition);
        model.Parametric.ApplyReading("voltage", 380, T0);
        model.Parametric.ApplyReading("current", 22, T0);

        Assert.Equal(14.5, model.Parametric.GetParameter("apparent_power").Coupling.MeasuredValue!.Value, 1);
    }

    [Theory]
    [InlineData("hydraulic", "voltage2", "нет аспекта «hydraulic»")]
    [InlineData("electrical", "voltage", "«voltage» уже существует")]
    public void AddParameter_ReportsErrorsAndLeavesModelUnchanged(string aspectId, string parameterId, string expected)
    {
        var model = TwinDocumentLoader.LoadFile(PumpMotorFile);
        var before = model.Parametric.Parameters.Count();
        var definition = new ParameterDefinition(aspectId, new ParameterDocument
        {
            Id = parameterId, Min = 0, Max = 500, Measure = "absolute", Fixation = new FixationDocument { DeltaMin = 1 },
            Quality = new QualityDocument { Warning = 1, Critical = 2 },
        });

        var error = Assert.Throws<TwinConfigurationException>(() => TwinDocumentLoader.AddParameter(model, definition));

        Assert.Contains(expected, error.Message);
        Assert.Equal(before, model.Parametric.Parameters.Count());
        Assert.False(model.Qualimetric.Criteria.ContainsKey("voltage2"));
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
