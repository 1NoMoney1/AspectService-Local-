using System.Net;
using System.Net.Http.Json;
using AspectService.API.Contracts;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Simulation;

namespace AspectService.API.Tests;

public class SimulatorApiTests
{
    [Fact]
    public async Task Simulators_AreListedWithProtocols()
    {
        await using var api = new ApiFactory();

        var simulators = await api.GetAsync<List<SimulatorResponse>>("/api/simulators");

        Assert.Equal(
            new[] { ("pump-01", "MQTT"), ("pump-02", "Modbus TCP") },
            simulators.Select(s => (s.DeviceId, s.Protocol)));
        Assert.All(simulators, s => Assert.Equal((true, PumpMotorFault.None), (s.Enabled, s.Fault)));
        Assert.Equal(Enum.GetValues<PumpMotorFault>(), simulators[0].AvailableFaults);
    }

    [Theory]
    [InlineData("pump-01")]
    [InlineData("pump-02")]
    public async Task Fault_IsVisibleInQualityAndCanBeCleared(string deviceId)
    {
        await using var api = new ApiFactory();
        var quality = $"/api/twins/{deviceId}/quality";
        await api.WaitForAsync<TwinQualityResponse>(quality, q => q.Status == QualityStatus.Normal, "данные в норме");

        var response = await api.PutAsync($"/api/simulators/{deviceId}/fault", new { fault = "VoltageSensorFailure" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PumpMotorFault.VoltageSensorFailure, (await response.Content.ReadFromJsonAsync<SimulatorResponse>(ApiFactory.Json))!.Fault);

        var failed = await api.WaitForAsync<TwinQualityResponse>(quality, q => Voltage(q).Status == QualityStatus.Critical, "отказ датчика напряжения");
        Assert.Contains("вне области определения", Voltage(failed).Reason);

        await api.PutAsync($"/api/simulators/{deviceId}/fault", new { fault = "None" });
        await api.WaitForAsync<TwinQualityResponse>(quality, q => q.Status == QualityStatus.Normal, "возврат в норму");
    }

    [Fact]
    public async Task UnknownFaultOrDevice_IsRejected()
    {
        await using var api = new ApiFactory();

        var badFault = await api.PutAsync("/api/simulators/pump-01/fault", new { fault = "Explosion" });
        Assert.Equal(HttpStatusCode.BadRequest, badFault.StatusCode);

        var badDevice = await api.PutAsync("/api/simulators/pump-99/fault", new { fault = "None" });
        Assert.Equal(HttpStatusCode.NotFound, badDevice.StatusCode);
    }

    private static ParameterQualitySummary Voltage(TwinQualityResponse quality) =>
        quality.Parameters.Single(p => p.ParameterId == "voltage");
}
