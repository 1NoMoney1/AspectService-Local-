using System.Text.Json;
using AspectService.Domain.Model;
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
}
