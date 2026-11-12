using System.Net;
using System.Net.Http.Json;
using AspectService.API.Contracts;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Tests;

public class TwinsApiTests
{
    private const string Twin = "/api/twins/pump-01";

    [Fact]
    public async Task Twin_ReceivesSimulatorDataThroughMqtt()
    {
        await using var api = new ApiFactory();

        var twin = await WaitForAllMeasuredAsync(api);

        Assert.Equal(QualityStatus.Normal, twin.Status);
        Assert.NotNull(twin.LastUpdate);
        Assert.Equal(new[] { "electrical", "thermal", "mechanical" }, twin.Aspects.Select(a => a.Id));

        var power = twin.Aspects.SelectMany(a => a.Parameters).Single(p => p.Id == "active_power");
        Assert.Equal(ParameterKind.Secondary, power.Kind);
        Assert.Equal("eval", power.Coupling.Operator);
        Assert.Equal(new[] { "voltage", "current", "power_factor" }, power.Coupling.Inputs);
        Assert.InRange(power.Coupling.Measured!.Value, 11, 13.5);
        Assert.Equal("%", power.Coupling.ResidualUnit);
    }

    [Fact]
    public async Task GetTwins_ListsStationAndPumps()
    {
        await using var api = new ApiFactory();

        var twins = await api.GetAsync<List<TwinSummaryResponse>>("/api/twins");

        Assert.Equal(new[] { "pump-01", "pump-02", "station-01" }, twins.Select(t => t.Id));
        var pump = twins[0];
        Assert.Equal(("Двигатель насосного агрегата №1", "station-01"), (pump.Name, pump.ParentId));
        Assert.Equal(new[] { "pump-01", "pump-02" }, twins[2].Subsystems);
    }

    [Fact]
    public async Task Quality_ListsAllParameters()
    {
        await using var api = new ApiFactory();
        await WaitForAllMeasuredAsync(api);

        var quality = await api.GetAsync<TwinQualityResponse>($"{Twin}/quality");

        Assert.Equal(QualityStatus.Normal, quality.Status);
        Assert.Equal(8, quality.Parameters.Count);
        // У уставки нет критерия: она проверяется только на область определения.
        Assert.All(quality.Parameters.Where(p => p.ParameterId != "speed_setpoint"), p => Assert.StartsWith("отклонение", p.Reason));
        Assert.StartsWith("критерий не задан", quality.Parameters.Single(p => p.ParameterId == "speed_setpoint").Reason);
    }

    [Fact]
    public async Task History_And_ValueAt()
    {
        await using var api = new ApiFactory();
        var url = $"{Twin}/parameters/winding_temperature";
        await api.WaitForAsync<ParameterResponse>(url, p => p.Temporal.HistoryCount > 0, "первое значение в истории");

        var history = await api.GetAsync<HistoryResponse>($"{url}/history");
        var first = history.Samples[0];
        Assert.Equal("°C", history.Dimension);

        var valueAt = await api.GetAsync<ValueAtResponse>($"{url}/value?at={Uri.EscapeDataString(first.Timestamp.ToString("O"))}");
        Assert.Equal(first.Value, valueAt.Value);

        var beforeStart = await api.GetAsync<ValueAtResponse>($"{url}/value?at=2020-01-01T00:00:00Z");
        Assert.Null(beforeStart.Value);

        var empty = await api.GetAsync<HistoryResponse>($"{url}/history?to=2020-01-01T00:00:00Z");
        Assert.Empty(empty.Samples);

        var missingAt = await api.CreateClient().GetAsync($"{url}/value");
        Assert.Equal(HttpStatusCode.BadRequest, missingAt.StatusCode);
    }

    [Theory]
    [InlineData("/api/twins/pump-99", "Двойник «pump-99» не найден.")]
    [InlineData("/api/twins/pump-01/parameters/pressure", "Параметр «pressure» у двойника «pump-01» не найден.")]
    [InlineData("/api/twins/pump-01/parameters/pressure/history", "Параметр «pressure» у двойника «pump-01» не найден.")]
    public async Task Unknown_ReturnsNotFound(string url, string detail)
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(detail, problem!.Detail);
    }

    [Fact]
    public async Task WeatherForecastTemplate_IsRemoved()
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().GetAsync("/weatherforecast");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_DescribesApi()
    {
        await using var api = new ApiFactory();

        var swagger = await api.CreateClient().GetStringAsync("/swagger/v1/swagger.json");

        Assert.Contains("/api/twins/{twinId}/parameters/{parameterId}/value", swagger);
        Assert.Contains("/api/simulators/{deviceId}/fault", swagger);
        Assert.Contains("Квалиметрическая оценка двойника", swagger);
    }

    internal static Task<TwinResponse> WaitForAllMeasuredAsync(ApiFactory api) =>
        api.WaitForAsync<TwinResponse>(
            Twin,
            twin => twin.Aspects.SelectMany(a => a.Parameters).All(p => p.Coupling.Measured is not null),
            "значения всех параметров");
}
