using System.Text.Json;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Persistence;

namespace AspectService.Infrastructure.Tests;

public sealed class JsonTwinSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"aspect-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Load_WithoutFile_ReturnsNothing()
    {
        Assert.Empty(new JsonTwinSettingsStore(_directory).Load("pump-01"));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Save_MergesParameters_AndSurvivesNewInstance()
    {
        var store = new JsonTwinSettingsStore(_directory);
        var voltage = new ParameterSettings(390, new QualityCriterion("voltage", 5, 10));
        var current = new ParameterSettings(22, null);
        var temperature = new ParameterSettings(null, new QualityCriterion("winding_temperature", 20, 40, ThresholdDirection.Upper));

        store.Save("pump-01", "voltage", new ParameterSettings(400, null));
        store.Save("pump-01", "current", current);
        store.Save("pump-01", "voltage", voltage);
        store.Save("pump-01", "winding_temperature", temperature);
        store.Save("pump-02", "speed", new ParameterSettings(1450, null));

        var reopened = new JsonTwinSettingsStore(_directory);
        var loaded = reopened.Load("pump-01");
        Assert.Equal(3, loaded.Count);
        Assert.Equal(voltage, loaded["voltage"]);
        Assert.Equal(current, loaded["current"]);
        Assert.Equal(temperature, loaded["winding_temperature"]);
        Assert.Equal(new ParameterSettings(1450, null), Assert.Single(reopened.Load("pump-02")).Value);
    }

    [Fact]
    public void File_UsesFieldsOfTwinDescription()
    {
        var store = new JsonTwinSettingsStore(_directory);
        store.Save("pump-01", "vibration", new ParameterSettings(2.0, new QualityCriterion("vibration", 1, 2.7, ThresholdDirection.Upper)));
        store.Save("pump-01", "current", new ParameterSettings(null, null));

        var path = store.FilePath("pump-01");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var parameters = document.RootElement.GetProperty("parameters");

        Assert.Equal("pump-01", document.RootElement.GetProperty("twinId").GetString());
        var vibration = parameters.GetProperty("vibration");
        Assert.Equal(2.0, vibration.GetProperty("expert").GetDouble());
        Assert.Equal(2.7, vibration.GetProperty("quality").GetProperty("critical").GetDouble());
        Assert.Equal("upper", vibration.GetProperty("quality").GetProperty("direction").GetString());

        // Сброшенные значения записываются явно, чтобы не взять их из описания двойника.
        Assert.Equal(JsonValueKind.Null, parameters.GetProperty("current").GetProperty("expert").ValueKind);
        Assert.Equal(JsonValueKind.Null, parameters.GetProperty("current").GetProperty("quality").ValueKind);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void HandWrittenFile_IsRead()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "pump-01.json"), """
            {
              // настройки, заданные вручную
              "parameters": {
                "speed": { "expert": 1450, "quality": { "warning": 1, "critical": 3 } },
              }
            }
            """);

        var speed = new JsonTwinSettingsStore(_directory).Load("pump-01")["speed"];

        Assert.Equal(new ParameterSettings(1450, new QualityCriterion("speed", 1, 3)), speed);
    }

    [Theory]
    [InlineData("""{ "parameters": { "speed": { "quality": { "warning": 5, "critical": 1 } } } }""", "speed")]
    [InlineData("""{ "parameters": { "speed": { "quality": { "warning": 5 } } } }""", "critical")]
    [InlineData("""{ "twinId": "pump-02" }""", "pump-02")]
    [InlineData("""{ "parameters": [ """, "некорректный JSON")]
    public void InvalidFile_IsReported(string json, string expected)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "pump-01.json"), json);

        var error = Assert.Throws<TwinConfigurationException>(() => new JsonTwinSettingsStore(_directory).Load("pump-01"));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void SourcesAndAddedParameters_AreStoredWithSettings_AndSurviveNewInstance()
    {
        var store = new JsonTwinSettingsStore(_directory);
        var speed = new DataSource("modbus", "8", "pump-02");
        var bearing = new ParameterDefinition("thermal", new ParameterDocument
        {
            Id = "bearing_temperature", Min = -40, Max = 150, Measure = "absolute",
            Fixation = new FixationDocument { DeltaMin = 0.5 },
            Source = new SourceDocument { Protocol = "modbus", Device = "pump-02", Address = "14" },
        });

        store.Save("pump-02", "voltage", new ParameterSettings(390, null));
        store.SaveSource("pump-02", "speed", speed);
        store.SaveSource("pump-02", "vibration", null);
        store.SaveAdded("pump-02", bearing);

        var reopened = new JsonTwinSettingsStore(_directory);
        Assert.Equal(390, reopened.Load("pump-02")["voltage"].ExpertValue);
        Assert.Equal(new Dictionary<string, DataSource?> { ["speed"] = speed, ["vibration"] = null }, reopened.LoadSources("pump-02"));
        var added = Assert.Single(reopened.LoadAdded("pump-02"));
        Assert.Equal(("thermal", "bearing_temperature", "14"), (added.AspectId, added.Parameter.Id, added.Parameter.Source!.Address));

        using var document = JsonDocument.Parse(File.ReadAllText(store.FilePath("pump-02")));
        Assert.Equal("read", document.RootElement.GetProperty("sources").GetProperty("speed").GetProperty("access").GetString());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("sources").GetProperty("vibration").ValueKind);
    }

    [Fact]
    public void RemoveAdded_DropsParameterWithItsSettingsAndSource()
    {
        var store = new JsonTwinSettingsStore(_directory);
        var definition = new ParameterDefinition("thermal", new ParameterDocument { Id = "x", Min = 0, Max = 1, Measure = "absolute" });
        store.SaveAdded("pump-01", definition);
        store.Save("pump-01", "x", new ParameterSettings(0.5, null));
        store.SaveSource("pump-01", "x", new DataSource("mqtt", "plant/x"));
        store.Save("pump-01", "voltage", new ParameterSettings(390, null));

        store.RemoveAdded("pump-01", "x");

        var reopened = new JsonTwinSettingsStore(_directory);
        Assert.Empty(reopened.LoadAdded("pump-01"));
        Assert.Empty(reopened.LoadSources("pump-01"));
        Assert.Equal(["voltage"], reopened.Load("pump-01").Keys);
    }

    [Fact]
    public void FileWithoutSourcesAndAddedParameters_KeepsDescription()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "pump-01.json"), """{ "parameters": { "speed": { "expert": 1450, "quality": null } } }""");

        var store = new JsonTwinSettingsStore(_directory);

        // Файл прежнего формата не снимает привязки, заданные описанием двойника.
        Assert.Empty(store.LoadSources("pump-01"));
        Assert.Empty(store.LoadAdded("pump-01"));
    }
}
