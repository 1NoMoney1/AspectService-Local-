using System.Net;
using System.Net.Http.Json;
using AspectService.API.Distributed;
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

        Assert.Equal(new SourceResponse("modbus", "8", "did:key:z6MkwCVD2XuVMMuDRXaqQL94ZHLZUh1HU6ksZbSMSGFTkq4X", DataAccess.Read), speed.Coupling.Source);
        Assert.Equal(DataAccess.ReadWrite, setpoint.Coupling.Source!.Access);
        Assert.Equal(new SourceResponse("mqtt", "aspect/devices/pump-01/electrical/voltage", null, DataAccess.Read), voltage.Coupling.Source);
        Assert.Null(power.Coupling.Source);
    }

    [Fact]
    public async Task LookupByDid_UsesCurrentBindingAndDeviceRoute()
    {
        await using var api = new ApiFactory();
        var parameter = await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/speed");
        var did = parameter.Coupling.Source!.Device;
        var path = $"/api/modbus/point?did={did}&tag=";
        var speed = await api.GetAsync<ModbusPointEndpoint.ModbusPoint>(path + "speed");
        Assert.Equal((did, "speed", 8, 9, "Read"), (speed.Did, speed.Tag, (int)speed.FirstRegister, speed.LastRegister, speed.Access));
        Assert.Equal((1, "float32", 1.0), ((int)speed.UnitId, speed.Format, speed.Scale));
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync(path + "bearing_temperature")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync("/api/modbus/point?did=did:example:unknown&tag=speed")).StatusCode);

        // Дополнительный тег задан старым именем подключения и доступен по DID сразу после добавления.
        var created = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters", BearingTemperature, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bearing = await api.GetAsync<ModbusPointEndpoint.ModbusPoint>(path + "bearing_temperature");
        Assert.Equal((14, 15), ((int)bearing.FirstRegister, bearing.LastRegister));
        Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().DeleteAsync("/api/twins/pump-02/parameters/bearing_temperature")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync(path + "bearing_temperature")).StatusCode);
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

    [Theory]
    [InlineData("нет-такого", "14", null, "Подключение к устройству Modbus «нет-такого» не настроено")]
    [InlineData("pump-02", "500", null, "не отдаёт регистры 500-501")]
    [InlineData("pump-02", "15", null, "не отдаёт регистры 15-16")]
    [InlineData("pump-02", "14", "double", "формат «double» не подходит")]
    public async Task Source_PointingNowhere_IsRejectedAtOnce(string device, string address, string? format, string expected)
    {
        await using var api = new ApiFactory();
        await api.WaitForAsync<ParameterResponse>("/api/twins/pump-02/parameters/vibration", p => p.Coupling.Measured is not null, "данные pump-02");

        var response = await api.PutAsync("/api/twins/pump-02/parameters/vibration/source", new { protocol = "modbus", device, address, format });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
        Assert.Equal("10", (await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/vibration")).Coupling.Source!.Address);
    }

    [Fact]
    public async Task Source_HasFormatAndScaleOfDataPoint()
    {
        await using var api = new ApiFactory();

        // Старшее слово вещественного значения, прочитанное как целое с масштабом: формат и масштаб применяет драйвер.
        var bound = await ReadAsync<ParameterResponse>(await api.PutAsync(
            "/api/twins/pump-02/parameters/vibration/source", new { protocol = "modbus", device = "pump-02", address = "10", format = "UInt16", scale = 0.001 }));

        Assert.Equal(("uint16", 0.001), (bound.Coupling.Source!.Format, bound.Coupling.Source.Scale));
        var vibration = await api.WaitForAsync<ParameterResponse>(
            "/api/twins/pump-02/parameters/vibration", p => p.Coupling.Measured > 10, "значение в формате uint16");
        Assert.InRange(vibration.Coupling.Measured!.Value, 16.2, 16.5);
    }

    [Theory]
    [InlineData("integer", null, HttpStatusCode.BadRequest)]
    [InlineData("integer", "int16", HttpStatusCode.Created)]
    public async Task IntegerParameter_NeedsIntegerFormatOfDataPoint(string type, string? format, HttpStatusCode expected)
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters", new
        {
            aspectId = "mechanical",
            parameter = new
            {
                id = "counter", type, min = -40000, max = 40000, measure = "absolute", fixation = new { deltaMin = 1 },
                source = new { protocol = "modbus", device = "pump-02", address = "14", format },
            },
        }, ApiFactory.Json);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
            Assert.Contains("нужен целочисленный формат", (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
        else
            await api.WaitForAsync<ParameterResponse>("/api/twins/pump-02/parameters/counter", p => p.Coupling.Measured is not null, "целое значение");
    }

    [Theory]
    [InlineData("ReadWrite")]
    [InlineData("Read")]
    public async Task WritablePoint_HasSingleParameter_SoCommandLimitsCannotBeBypassed(string access)
    {
        await using var api = new ApiFactory();

        // Частота вращения допускает до 1600 об/мин, уставка - до 1500: через неё команду 1600 не передать.
        var response = await api.PutAsync(
            "/api/twins/pump-02/parameters/speed/source", new { protocol = "modbus", device = "pump-02", address = "12", access });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("уже привязана к параметру «pump-02/speed_setpoint»", (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);

        var command = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters/speed/command", new { value = 1600 }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, command.StatusCode);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a b+#")]
    [InlineData("a/b")]
    public async Task AddParameter_WithUnsafeId_IsRejected(string id)
    {
        await using var api = new ApiFactory();

        var response = await api.CreateClient().PostAsJsonAsync("/api/twins/pump-02/parameters", new
        {
            aspectId = "thermal",
            parameter = new { id, min = 0, max = 100, measure = "absolute", fixation = new { deltaMin = 0.1 } },
        }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("некорректен", (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
        Assert.False(File.Exists(Path.Combine(api.SettingsDirectory, "pump-02.json")));
    }

    [Fact]
    public async Task HistoryOfOtherParameters_IsWritten_WhenOneParameterCannotBeSaved()
    {
        var dataDirectory = ApiFactory.NewDataDirectory();
        try
        {
            // На месте каталога истории напряжения лежит файл: историю этого параметра записать нельзя.
            var pump = Path.Combine(dataDirectory, "history", "pump-01");
            Directory.CreateDirectory(pump);
            File.WriteAllText(Path.Combine(pump, "voltage"), "");

            await using var api = new ApiFactory(dataDirectory);
            await TwinsApiTests.WaitForAllMeasuredAsync(api);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!Directory.Exists(Path.Combine(pump, "current")) || !Directory.Exists(Path.Combine(dataDirectory, "history", "station-01", "total_power")))
                await Task.Delay(100, timeout.Token);

            Assert.NotEmpty(Directory.GetFiles(Path.Combine(pump, "current"), "*.jsonl"));
            Assert.True(File.Exists(Path.Combine(pump, "voltage")));
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(dataDirectory);
        }
    }

    [Fact]
    public async Task ParameterWithoutFreshData_IsUnknown_NotJudgedByLastValue()
    {
        await using var api = new ApiFactory(settings: new Dictionary<string, string?> { ["Twins:StaleAfter"] = "00:00:01" });
        const string Pump = "/api/twins/pump-02";
        await api.WaitForAsync<TwinQualityResponse>($"{Pump}/quality", q => q.Status == QualityStatus.Normal, "pump-02 в норме");

        // Датчик тока «отключается»: привязка снята, последнее значение остаётся в модели.
        await ReadAsync<ParameterResponse>(await api.CreateClient().DeleteAsync($"{Pump}/parameters/current/source"));

        var current = await api.WaitForAsync<ParameterResponse>(
            $"{Pump}/parameters/current", p => p.Quality.Status == QualityStatus.Unknown, "ток без свежих данных");
        Assert.StartsWith("данные устарели: нет обновления", current.Quality.Reason);
        Assert.InRange(current.Coupling.Measured!.Value, 20, 24);

        // Мощность вычисляется по току, поэтому тоже не может считаться актуальной; остальные параметры в норме.
        var quality = await api.WaitForAsync<TwinQualityResponse>(
            $"{Pump}/quality", q => q.Parameters.Single(p => p.ParameterId == "active_power").Status == QualityStatus.Unknown, "мощность по устаревшему току");
        Assert.Equal(QualityStatus.Unknown, quality.Status);
        Assert.Equal(QualityStatus.Normal, quality.Parameters.Single(p => p.ParameterId == "voltage").Status);

        var station = await api.GetAsync<TwinQualityResponse>("/api/twins/station-01/quality");
        Assert.Equal(QualityStatus.Unknown, station.Status);
        Assert.Equal(QualityStatus.Unknown, station.Parameters.Single(p => p.ParameterId == "total_power").Status);

        // Связь восстановлена: оценка снова по текущему значению.
        await ReadAsync<ParameterResponse>(await api.PutAsync($"{Pump}/parameters/current/source", new { protocol = "modbus", device = "pump-02", address = "2" }));
        await api.WaitForAsync<TwinQualityResponse>($"{Pump}/quality", q => q.Status == QualityStatus.Normal, "pump-02 снова в норме");
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }
}
