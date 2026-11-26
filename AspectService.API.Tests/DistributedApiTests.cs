using System.Net;
using System.Net.Http.Json;
using AspectService.API.Contracts;
using AspectService.API.Distributed;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Simulation;

namespace AspectService.API.Tests;

/// <summary>
/// Распределённый режим: pump-01 публикует данные по MQTT, pump-02 опрашивает шлюз Modbus → MQTT,
/// каждый двойник ведёт свой узел, станция считается по репликам насосов, а клиент обращается
/// только к API-шлюзу.
/// </summary>
public class DistributedApiTests
{
    private const string Station = "/api/twins/station-01";

    [Fact]
    public async Task Gateway_ServesStationComputedOnItsOwnNode()
    {
        await using var cluster = Cluster.Start();

        var total = await cluster.WaitForAsync<ParameterResponse>(
            $"{Station}/parameters/total_power", p => p.Coupling.Measured is not null, "суммарная мощность станции");
        Assert.Equal("sum(sub.active_power)", total.Coupling.Expression);
        Assert.InRange(total.Coupling.Measured!.Value, 22, 27);

        // Каждый двойник ведёт свой узел, шлюз собирает их в один список и восстанавливает иерархию.
        var twins = await cluster.WaitForAsync<List<TwinSummaryResponse>>(
            "/api/twins", list => list.Count == 3 && list.All(t => t.Status == QualityStatus.Normal), "три двойника в норме");
        Assert.Equal(new[] { "pump-01", "pump-02", "station-01" }, twins.Select(t => t.Id));
        Assert.Equal(new[] { "station-01", "station-01", null }, twins.Select(t => t.ParentId));

        var pump = await cluster.GetAsync<TwinResponse>("/api/twins/pump-02");
        Assert.Equal("station-01", pump.ParentId);
        Assert.All(pump.Aspects.SelectMany(a => a.Parameters), p => Assert.NotNull(p.Coupling.Measured));

        var nodes = await cluster.GetAsync<List<NodeResponse>>("/api/nodes");
        Assert.Equal(
            new[] { "broker", "devices", "gateway", "history", "modbus-gateway", "twin-pump-01", "twin-pump-02", "twin-station-01" },
            nodes.Select(n => n.Id));
        Assert.All(nodes, n => Assert.True(n.Online));
        Assert.Equal(new[] { "station-01" }, nodes.Single(n => n.Id == "twin-station-01").Twins);
        Assert.Equal(NodeRole.ModbusGateway, nodes.Single(n => n.Id == "modbus-gateway").Role);
    }

    [Fact]
    public async Task CommandsThroughGateway_ReachMqttDeviceAndModbusDeviceViaEdgeGateway()
    {
        await using var cluster = Cluster.Start();
        foreach (var twin in new[] { "pump-01", "pump-02" })
            await cluster.WaitForAsync<ParameterResponse>(
                $"/api/twins/{twin}/parameters/speed_setpoint", p => p.Coupling.Measured == 1460, $"уставка {twin}");

        // pump-01: узел двойника → брокер → устройство; pump-02: узел двойника → брокер → шлюз сбора → Modbus TCP.
        foreach (var twin in new[] { "pump-01", "pump-02" })
        {
            var response = await cluster.Client().PostAsJsonAsync($"/api/twins/{twin}/parameters/speed_setpoint/command", new { value = 1350 }, ApiFactory.Json);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        foreach (var twin in new[] { "pump-01", "pump-02" })
            await cluster.WaitForAsync<ParameterResponse>(
                $"/api/twins/{twin}/parameters/speed_setpoint", p => p.Coupling.Measured == 1350, $"{twin} подтвердил уставку");
    }

    [Fact]
    public async Task ParameterAddedOnTwinNode_IsPolledByEdgeGateway()
    {
        await using var cluster = Cluster.Start();
        var speed = await cluster.WaitForAsync<ParameterResponse>("/api/twins/pump-02/parameters/speed", p => p.Coupling.Measured is not null, "данные pump-02");

        // Узел двойника публикует новую привязку, и шлюз сбора начинает опрашивать регистр без перезапуска.
        var response = await cluster.Client().PostAsJsonAsync("/api/twins/pump-02/parameters", SourcesAndCommandsApiTests.BearingTemperature, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var bearing = await cluster.WaitForAsync<ParameterResponse>(
            "/api/twins/pump-02/parameters/bearing_temperature", p => p.Coupling.Measured is not null, "температура подшипника через шлюз сбора");
        Assert.InRange(bearing.Coupling.Measured!.Value, 50, 60);

        using var edge = cluster.Client("modbus-gateway");
        var point = await edge.GetFromJsonAsync<ModbusPointEndpoint.ModbusPoint>(
            $"/api/modbus/point?did={speed.Coupling.Source!.Device}&tag=bearing_temperature");
        Assert.NotNull(point);
        Assert.Equal((14, 15), ((int)point.FirstRegister, point.LastRegister));
    }

    [Fact]
    public async Task SilentDevices_MakeTwinsAndStationUnknown_NotNormalByLastValues()
    {
        await using var cluster = Cluster.Start(new Dictionary<string, string?> { ["Twins:StaleAfter"] = "00:00:02" });
        await cluster.WaitForAsync<TwinQualityResponse>($"{Station}/quality", q => q.Status == QualityStatus.Normal, "станция в норме");

        // Устройства замолчали: узлы двойников работают, но данных нет. Реплики насосов на узле станции тоже устаревают.
        await cluster.StopAsync("devices");

        var station = await cluster.WaitForAsync<TwinQualityResponse>(
            $"{Station}/quality",
            q => q.Status == QualityStatus.Unknown && q.Subsystems.All(s => s.Status == QualityStatus.Unknown),
            "станция и насосы без свежих данных");
        Assert.All(station.Parameters, p => Assert.StartsWith("данные устарели", p.Reason));

        var twins = await cluster.WaitForAsync<List<TwinSummaryResponse>>(
            "/api/twins", list => list.All(t => t.Status == QualityStatus.Unknown), "двойники без свежих данных");
        Assert.Equal(3, twins.Count);
    }

    [Fact]
    public async Task Gateway_ServesDashboard()
    {
        await using var cluster = Cluster.Start();

        var page = await cluster.Client().GetAsync("/dashboard.html");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("графики параметров", await page.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FaultSentThroughGateway_ReachesDeviceAndStation()
    {
        await using var cluster = Cluster.Start();
        await cluster.WaitForAsync<TwinQualityResponse>($"{Station}/quality", q => q.Status == QualityStatus.Normal, "станция в норме");

        var simulators = await cluster.GetAsync<List<SimulatorResponse>>("/api/simulators");
        Assert.Equal(new[] { ("pump-01", "MQTT"), ("pump-02", "Modbus TCP") }, simulators.OrderBy(s => s.DeviceId).Select(s => (s.DeviceId, s.Protocol)));

        // Команда идёт по MQTT на узел устройств, данные pump-02 - через шлюз Modbus на узел pump-02,
        // а его результаты - на узел станции.
        var response = await cluster.PutAsync("/api/simulators/pump-02/fault", new { fault = "Overload" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var quality = await cluster.WaitForAsync<TwinQualityResponse>(
            $"{Station}/quality",
            q => q.Subsystems.Any(s => s.TwinId == "pump-02" && s.Status == QualityStatus.Critical),
            "перегрузка pump-02 в оценке станции");
        Assert.Equal(QualityStatus.Critical, quality.Status);
        Assert.Contains(quality.Subsystems, s => s.TwinId == "pump-01" && s.Status == QualityStatus.Normal);

        await cluster.WaitForAsync<List<SimulatorResponse>>(
            "/api/simulators", list => list.Single(s => s.DeviceId == "pump-02").Fault == PumpMotorFault.Overload, "узел устройств подтвердил неисправность");
    }

    [Fact]
    public async Task CriterionChangedOnPumpNode_IsReplicatedToStation()
    {
        await using var cluster = Cluster.Start();
        await cluster.WaitForAsync<TwinQualityResponse>($"{Station}/quality", q => q.Status == QualityStatus.Normal, "станция в норме");

        // Ток pump-01 немного отклоняется от ve = 22 А: при порогах 0,001 % он становится критичным.
        var response = await cluster.PutAsync("/api/twins/pump-01/parameters/current/criterion", new { warning = 0.0005, critical = 0.001 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Узел станции получает новый критерий от узла pump-01 и сам переоценивает реплику.
        await cluster.WaitForAsync<TwinQualityResponse>(
            $"{Station}/quality",
            q => q.Subsystems.Any(s => s.TwinId == "pump-01" && s.Status == QualityStatus.Critical),
            "новый критерий pump-01 в оценке станции");

        var invalid = await cluster.PutAsync("/api/twins/pump-01/parameters/current/expert", new { value = 1000 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var missing = await cluster.Client().GetAsync("/api/twins/pump-09");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task History_IsWrittenByArchiveNodeAndReadThroughGateway()
    {
        await using var cluster = Cluster.Start();
        const string voltage = "/api/twins/pump-02/parameters/voltage";

        await cluster.WaitForAsync<ParameterResponse>(voltage, p => p.Temporal.HistoryCount >= 2, "два значения в истории pump-02");

        // Узел pump-02 не пишет файлы: зафиксированные значения записывает архив истории.
        var files = Path.Combine(cluster.HistoryDirectory, "pump-02", "voltage");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!(Directory.Exists(files) && Directory.GetFiles(files, "*.jsonl").Length > 0))
            await Task.Delay(100, timeout.Token);

        var history = await cluster.GetAsync<HistoryResponse>($"{voltage}/history");
        Assert.True(history.Samples.Count >= 2);
        Assert.False(Directory.Exists(Path.Combine(cluster.HistoryDirectory, "station-01", "pump-02")));
    }

    [Fact]
    public async Task StoppedNode_IsReportedUnavailable_AndStationKeepsWorking()
    {
        await using var cluster = Cluster.Start();
        await cluster.WaitForAsync<TwinQualityResponse>($"{Station}/quality", q => q.Status == QualityStatus.Normal, "станция в норме");

        await cluster.StopAsync("twin-pump-02");

        await cluster.WaitForStatusAsync("/api/twins/pump-02", HttpStatusCode.ServiceUnavailable, "узел pump-02 недоступен");
        var nodes = await cluster.GetAsync<List<NodeResponse>>("/api/nodes");
        Assert.False(nodes.Single(n => n.Id == "twin-pump-02").Online);

        var twins = await cluster.GetAsync<List<TwinSummaryResponse>>("/api/twins");
        Assert.Equal(QualityStatus.Unknown, twins.Single(t => t.Id == "pump-02").Status);

        // Станция работает на последних значениях реплики pump-02.
        var station = await cluster.GetAsync<TwinQualityResponse>($"{Station}/quality");
        Assert.Equal(new[] { "pump-01", "pump-02" }, station.Subsystems.Select(s => s.TwinId));
    }
}
