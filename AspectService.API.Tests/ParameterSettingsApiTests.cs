using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AspectService.API.Contracts;
using AspectService.Domain.Model.Qualimetry;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Tests;

public class ParameterSettingsApiTests
{
    private const string Voltage = "/api/twins/pump-01/parameters/voltage";

    [Fact]
    public async Task ExpertValue_ChangesResidualAndQuality()
    {
        await using var api = new ApiFactory();
        await TwinsApiTests.WaitForAllMeasuredAsync(api);

        // Напряжение около 380 В против ve = 300 В: невязка больше 26 % при критическом пороге 10 %.
        var changed = await ReadAsync<ParameterResponse>(await api.PutAsync($"{Voltage}/expert", new { value = 300 }));
        Assert.Equal(300, changed.Coupling.Expert);
        Assert.Equal(QualityStatus.Critical, changed.Quality.Status);

        var reset = await ReadAsync<ParameterResponse>(await api.PutAsync($"{Voltage}/expert", new { value = (double?)null }));
        Assert.Null(reset.Coupling.Residual);
        Assert.Equal(QualityStatus.Unknown, reset.Quality.Status);
        Assert.Equal("невязка не определена", reset.Quality.Reason);
    }

    [Fact]
    public async Task ExpertValue_OutsideDomain_IsRejected()
    {
        await using var api = new ApiFactory();

        var response = await api.PutAsync($"{Voltage}/expert", new { value = 1000 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Экспертное значение параметра «voltage» вне области определения [0; 460].", problem!.Detail);
    }

    [Fact]
    public async Task Criterion_CanBeReplacedAndRemoved()
    {
        await using var api = new ApiFactory();
        await TwinsApiTests.WaitForAllMeasuredAsync(api);
        await api.PutAsync($"{Voltage}/expert", new { value = 300 });

        var relaxed = await ReadAsync<ParameterResponse>(
            await api.PutAsync($"{Voltage}/criterion", new { warning = 50, critical = 60, direction = "Upper" }));
        Assert.Equal(new CriterionResponse(50, 60, ThresholdDirection.Upper), relaxed.Quality.Criterion);
        Assert.Equal(QualityStatus.Normal, relaxed.Quality.Status);

        var removed = await ReadAsync<ParameterResponse>(await api.CreateClient().DeleteAsync($"{Voltage}/criterion"));
        Assert.Null(removed.Quality.Criterion);
        Assert.Equal("критерий не задан, значение в области определения", removed.Quality.Reason);
    }

    [Fact]
    public async Task Criterion_Validation()
    {
        await using var api = new ApiFactory();

        var inverted = await api.PutAsync($"{Voltage}/criterion", new { warning = 5, critical = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);
        var problem = await inverted.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Критический порог не может быть меньше порога предупреждения.", problem!.Detail);

        var incomplete = await api.PutAsync($"{Voltage}/criterion", new { warning = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
    }

    [Fact]
    public async Task Settings_AreSavedToJson_AndSurviveRestart()
    {
        var data = ApiFactory.NewDataDirectory();
        try
        {
            await using (var first = new ApiFactory(data))
            {
                await ReadAsync<ParameterResponse>(await first.PutAsync($"{Voltage}/expert", new { value = 390 }));
                await ReadAsync<ParameterResponse>(await first.PutAsync(
                    "/api/twins/pump-01/parameters/current/criterion", new { warning = 15, critical = 25, direction = "Upper" }));
                await ReadAsync<ParameterResponse>(await first.CreateClient().DeleteAsync("/api/twins/pump-01/parameters/speed/criterion"));

                var file = Path.Combine(first.SettingsDirectory, "pump-01.json");
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                var parameters = document.RootElement.GetProperty("parameters");
                Assert.Equal(390, parameters.GetProperty("voltage").GetProperty("expert").GetDouble());
                Assert.Equal(JsonValueKind.Null, parameters.GetProperty("speed").GetProperty("quality").ValueKind);
            }

            await using var second = new ApiFactory(data, new Dictionary<string, string?> { ["Simulator:Enabled"] = "false" });

            var voltage = await second.GetAsync<ParameterResponse>(Voltage);
            Assert.Equal(390, voltage.Coupling.Expert);
            Assert.Equal(new CriterionResponse(5, 10, ThresholdDirection.Both), voltage.Quality.Criterion);

            var current = await second.GetAsync<ParameterResponse>("/api/twins/pump-01/parameters/current");
            Assert.Equal(new CriterionResponse(15, 25, ThresholdDirection.Upper), current.Quality.Criterion);

            var speed = await second.GetAsync<ParameterResponse>("/api/twins/pump-01/parameters/speed");
            Assert.Null(speed.Quality.Criterion);
            Assert.Equal(1460, speed.Coupling.Expert);

            // Двойник без изменений берёт настройки только из описания.
            var other = await second.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/voltage");
            Assert.Equal(380, other.Coupling.Expert);
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(data);
        }
    }

    [Fact]
    public async Task SavedSettings_ThatNoLongerFit_AreSkipped()
    {
        var data = ApiFactory.NewDataDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(data, "settings"));
            await File.WriteAllTextAsync(Path.Combine(data, "settings", "pump-01.json"), """
                {
                  "twinId": "pump-01",
                  "parameters": {
                    "voltage": { "expert": 1000, "quality": null },
                    "torque": { "expert": 50, "quality": null },
                    "speed": { "expert": 1450, "quality": { "warning": 1, "critical": 3 } }
                  }
                }
                """);

            await using var api = new ApiFactory(data);

            var voltage = await api.GetAsync<ParameterResponse>(Voltage);
            Assert.Equal(380, voltage.Coupling.Expert);
            Assert.NotNull(voltage.Quality.Criterion);

            var speed = await api.GetAsync<ParameterResponse>("/api/twins/pump-01/parameters/speed");
            Assert.Equal(1450, speed.Coupling.Expert);
            Assert.Equal(new CriterionResponse(1, 3, ThresholdDirection.Both), speed.Quality.Criterion);
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(data);
        }
    }

    [Fact]
    public async Task FailedSave_LeavesSettingsUnchanged()
    {
        await using var api = new ApiFactory();

        // Каталог на месте файла настроек: записать файл не получится.
        Directory.CreateDirectory(Path.Combine(api.SettingsDirectory, "pump-01.json"));

        var response = await api.PutAsync($"{Voltage}/expert", new { value = 390 });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var voltage = await api.GetAsync<ParameterResponse>(Voltage);
        Assert.Equal(380, voltage.Coupling.Expert);
        Assert.False(File.Exists(Path.Combine(api.SettingsDirectory, "pump-01.json.tmp")));
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }
}
