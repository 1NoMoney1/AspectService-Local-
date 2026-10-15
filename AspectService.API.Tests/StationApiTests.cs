using AspectService.API.Contracts;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.API.Tests;

/// <summary>
/// Насосная станция: pump-01 передаёт данные по MQTT, pump-02 опрашивается по Modbus TCP,
/// а параметры станции вычисляются по обоим насосам.
/// </summary>
public class StationApiTests
{
    private const string Station = "/api/twins/station-01";

    [Fact]
    public async Task Station_IsComputedFromPumpsOnDifferentProtocols()
    {
        await using var api = new ApiFactory();

        var total = await api.WaitForAsync<ParameterResponse>(
            $"{Station}/parameters/total_power", p => p.Coupling.Measured is not null, "суммарная мощность");

        Assert.Equal(new[] { "pump-01/active_power", "pump-02/active_power" }, total.Coupling.Inputs);
        Assert.Equal("sum(sub.active_power)", total.Coupling.Expression);
        Assert.InRange(total.Coupling.Measured!.Value, 22, 27);

        var pump2 = await api.GetAsync<ParameterResponse>("/api/twins/pump-02/parameters/active_power");
        Assert.NotNull(pump2.Coupling.Measured);

        var station = await api.GetAsync<TwinResponse>(Station);
        Assert.Null(station.ParentId);
        Assert.Equal(new[] { "pump-01", "pump-02" }, station.Subsystems);
    }

    [Fact]
    public async Task StationQuality_IncludesSubsystems()
    {
        await using var api = new ApiFactory();
        await api.WaitForAsync<TwinQualityResponse>($"{Station}/quality", q => q.Status == QualityStatus.Normal, "станция в норме");

        // Перегрузка второго насоса: его ток и мощность критичны, суммарная мощность станции растёт.
        await api.PutAsync("/api/simulators/pump-02/fault", new { fault = "Overload" });

        var quality = await api.WaitForAsync<TwinQualityResponse>(
            $"{Station}/quality",
            q => q.Subsystems.Any(s => s.TwinId == "pump-02" && s.Status == QualityStatus.Critical),
            "перегрузка pump-02 в оценке станции");

        Assert.Equal(QualityStatus.Critical, quality.Status);
        Assert.Contains(quality.Subsystems, s => s.TwinId == "pump-01" && s.Status == QualityStatus.Normal);
    }
}
