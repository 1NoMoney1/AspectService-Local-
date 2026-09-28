using System.Net;
using System.Net.Http.Json;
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

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }
}
