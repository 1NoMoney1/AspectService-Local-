using System.Net;
using System.Net.Http.Json;
using AspectService.API.Contracts;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Tests;

/// <summary>
/// Связь двойника с устройствами: привязка параметров к точкам данных (тегам), параметры, добавленные
/// через API, и обратное направление - команды от модели устройству.
/// </summary>
public class SourcesAndCommandsApiTests
{
    internal static readonly object BearingTemperature = new
    {
        aspectId = "thermal",
        parameter = new
        {
            id = "bearing_temperature",
            name = "Температура подшипника",
            min = -40,
            max = 150,
            dimension = "°C",
            expert = 55,
            measure = "absolute",
            fixation = new { interval = "00:00:10", deltaMin = 0.5 },
            quality = new { warning = 15, critical = 30, direction = "Upper" },
            source = new { protocol = "modbus", device = "pump-02", address = "14" },
        },
    };

    [Fact]
    public async Task Parameters_ShowDataPointsTheyAreBoundTo()
    {
        await using var api = new ApiFactory();

        var speed = await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/speed");
        var setpoint = await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/speed_setpoint");
        var voltage = await api.GetAsync<ParameterResponse>("/api/twins/pump-01/parameters/voltage");
        var power = await api.GetAsync<ParameterResponse>("/api/twins/pump-01/parameters/active_power");

        Assert.Equal(new SourceResponse("modbus", "8", "pump-02", DataAccess.Read), speed.Coupling.Source);
        Assert.Equal(DataAccess.ReadWrite, setpoint.Coupling.Source!.Access);
        Assert.Equal(new SourceResponse("mqtt", "aspect/devices/pump-01/electrical/voltage", null, DataAccess.Read), voltage.Coupling.Source);
        Assert.Null(power.Coupling.Source);
    }

    [Theory]
    [InlineData("pump-01", "mqtt")]
    [InlineData("pump-02", "modbus")]
    public async Task Command_ChangesSetpointOfDevice_AndTwinSeesTheNewRegime(string twinId, string protocol)
    {
        await using var api = new ApiFactory();
        var parameters = $"/api/twins/{twinId}/parameters";
        await api.WaitForAsync<ParameterResponse>($"{parameters}/speed_setpoint", p => p.Coupling.Measured == 1460, "уставка от устройства");

        var response = await api.CreateClient().PostAsJsonAsync($"{parameters}/speed_setpoint/command", new { value = 1300 }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var command = (await response.Content.ReadFromJsonAsync<CommandResponse>(ApiFactory.Json))!;
        Assert.Equal((twinId, "speed_setpoint", 1300.0, protocol), (command.TwinId, command.ParameterId, command.Value, command.Source.Protocol));

        // Устройство подтверждает уставку измерением, скорость снижается, и двойник оценивает новый режим.
        await api.WaitForAsync<ParameterResponse>($"{parameters}/speed_setpoint", p => p.Coupling.Measured == 1300, "устройство подтвердило уставку");
        var speed = await api.WaitForAsync<ParameterResponse>(
            $"{parameters}/speed", p => p.Coupling.Measured < 1320, "частота вращения вышла на новую уставку");
        Assert.Equal(QualityStatus.Critical, speed.Quality.Status);
    }

    [Theory]
    [InlineData("speed", 1000, "только для чтения")]
    [InlineData("speed_setpoint", 2000, "области определения [0; 1500]")]
    [InlineData("active_power", 10, "вторичный")]
    public async Task Command_IsCheckedByModelBeforeItReachesDevice(string parameterId, double value, string expected)
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().PostAsJsonAsync($"/api/twins/pump-02/parameters/{parameterId}/command", new { value }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
    }

    [Fact]
    public async Task Source_CanBeChangedAndRemoved_AndSurvivesRestart()
    {
        var dataDirectory = ApiFactory.NewDataDirectory();
        try
        {
            await using (var api = new ApiFactory(dataDirectory))
            {
                // Ошибка наладчика: вибрация привязана к регистру частоты вращения - двойник сразу это видит.
                var rebound = await ReadAsync<ParameterResponse>(await api.PutAsync(
                    "/api/twins/pump-02/parameters/vibration/source", new { protocol = "modbus", device = "pump-02", address = "8" }));
                Assert.Equal("8", rebound.Coupling.Source!.Address);
                var vibration = await api.WaitForAsync<ParameterResponse>(
                    "/api/twins/pump-02/parameters/vibration", p => p.Coupling.Measured > 1000, "значение из нового регистра");
                Assert.Equal(QualityStatus.Critical, vibration.Quality.Status);

                var unbound = await ReadAsync<ParameterResponse>(await api.CreateClient().DeleteAsync("/api/twins/pump-02/parameters/speed/source"));
                Assert.Null(unbound.Coupling.Source);
            }

            await using (var api = new ApiFactory(dataDirectory))
            {
                Assert.Equal("8", (await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/vibration")).Coupling.Source!.Address);
                Assert.Null((await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/speed")).Coupling.Source);
            }
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(dataDirectory);
        }
    }

    [Theory]
    [InlineData("voltage", "opcua", "ns=2;s=Pump.U", "протокол «opcua» не поддерживается")]
    [InlineData("voltage", "modbus", "HR1", "не подходит для Modbus")]
    [InlineData("active_power", "modbus", "0", "вторичный")]
    public async Task Source_IsValidated(string parameterId, string protocol, string address, string expected)
    {
        await using var api = new ApiFactory();

        var response = await api.PutAsync($"/api/twins/pump-02/parameters/{parameterId}/source", new { protocol, address });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
    }

    [Fact]
    public async Task AddedParameter_ReadsDeviceRegister_SurvivesRestart_AndCanBeRemoved()
    {
        var dataDirectory = ApiFactory.NewDataDirectory();
        const string Bearing = "/api/twins/pump-02/parameters/bearing_temperature";
        try
        {
            await using (var api = new ApiFactory(dataDirectory))
            {
                var response = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters", BearingTemperature, ApiFactory.Json);

                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal(Bearing, response.Headers.Location?.OriginalString);
                var created = (await response.Content.ReadFromJsonAsync<ParameterResponse>(ApiFactory.Json))!;
                Assert.Equal(("thermal", "14"), (created.AspectId, created.Coupling.Source!.Address));

                // Опрос нового регистра начинается без перезапуска.
                var bearing = await api.WaitForAsync<ParameterResponse>(Bearing, p => p.Coupling.Measured is not null, "температура подшипника");
                Assert.InRange(bearing.Coupling.Measured!.Value, 50, 60);
                Assert.Equal(QualityStatus.Normal, bearing.Quality.Status);
            }

            await using (var api = new ApiFactory(dataDirectory))
            {
                await api.WaitForAsync<ParameterResponse>(Bearing, p => p.Coupling.Measured is not null, "параметр восстановлен после перезапуска");

                var described = await api.CreateClient().DeleteAsync("/api/twins/pump-02/parameters/voltage");
                Assert.Equal(HttpStatusCode.BadRequest, described.StatusCode);
                Assert.Contains("описанием двойника", (await described.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);

                Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().DeleteAsync(Bearing)).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync(Bearing)).StatusCode);
            }

            await using (var api = new ApiFactory(dataDirectory))
                Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync(Bearing)).StatusCode);
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(dataDirectory);
        }
    }

    [Theory]
    [InlineData("electrical", "voltage", "«voltage» уже существует")]
    [InlineData("hydraulic", "pressure", "нет аспекта «hydraulic»")]
    public async Task AddParameter_WithInvalidDescription_IsRejected(string aspectId, string parameterId, string expected)
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters", new
        {
            aspectId,
            parameter = new { id = parameterId, min = 0, max = 10, measure = "absolute", fixation = new { deltaMin = 0.1 } },
        }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }
}
