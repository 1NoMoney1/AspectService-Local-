using System.Net;
using System.Net.Http.Json;
using AspectService.API.Contracts;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Simulation;

namespace AspectService.API.Tests;

public class SimulatorApiTests
{
    private const string Quality = "/api/twins/pump-01/quality";

    [Fact]
    public async Task Fault_IsVisibleInQualityAndCanBeCleared()
    {
        await using var api = new ApiFactory();
        await TwinsApiTests.WaitForAllMeasuredAsync(api);

        var state = await api.GetAsync<SimulatorResponse>("/api/simulator");
        Assert.Equal(("pump-01", true, PumpMotorFault.None), (state.DeviceId, state.Enabled, state.Fault));
        Assert.Equal(Enum.GetValues<PumpMotorFault>(), state.AvailableFaults);

        var response = await api.PutAsync("/api/simulator/fault", new { fault = "VoltageSensorFailure" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PumpMotorFault.VoltageSensorFailure, (await response.Content.ReadFromJsonAsync<SimulatorResponse>(ApiFactory.Json))!.Fault);

        var failed = await api.WaitForAsync<TwinQualityResponse>(Quality, q => Voltage(q).Status == QualityStatus.Critical, "отказ датчика напряжения");
        Assert.Equal(QualityStatus.Critical, failed.Status);
        Assert.Contains("вне области определения", Voltage(failed).Reason);

        await api.PutAsync("/api/simulator/fault", new { fault = "None" });
        await api.WaitForAsync<TwinQualityResponse>(Quality, q => q.Status == QualityStatus.Normal, "возврат в норму");
    }

    [Fact]
    public async Task UnknownFault_IsRejected()
    {
        await using var api = new ApiFactory();

        var response = await api.PutAsync("/api/simulator/fault", new { fault = "Explosion" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static ParameterQualitySummary Voltage(TwinQualityResponse quality) =>
        quality.Parameters.Single(p => p.ParameterId == "voltage");
}
