using AspectService.Domain.Model.Coupling;
using AspectService.Infrastructure.Sources;

namespace AspectService.Infrastructure.Tests;

public class SourceProtocolsTests
{
    [Theory]
    [InlineData("8", null, "8", null, true)]          // те же регистры 8-9
    [InlineData("8", null, "08", null, true)]         // тот же адрес, записанный иначе
    [InlineData("8", null, "9", "uint16", true)]      // младшее слово того же значения
    [InlineData("8", null, "10", null, false)]        // соседнее значение
    [InlineData("8", "int16", "9", "int16", false)]   // соседние одиночные регистры
    public void SamePoint_ComparesModbusRegisterRanges(string left, string? leftFormat, string right, string? rightFormat, bool same)
    {
        var a = Binding("speed", new DataSource("modbus", left, format: leftFormat));
        var b = Binding("other", new DataSource("modbus", right, "pump-02", format: rightFormat));

        Assert.Equal(same, SourceProtocols.SamePoint(a, b));
        Assert.Equal(same, SourceProtocols.SamePoint(b, a));
    }

    [Fact]
    public void SamePoint_DistinguishesDevicesProtocolsAndTopics()
    {
        var register = Binding("a", new DataSource("modbus", "8"));

        Assert.False(SourceProtocols.SamePoint(register, Binding("b", new DataSource("modbus", "8", "pump-03"))));
        Assert.False(SourceProtocols.SamePoint(register, Binding("b", new DataSource("mqtt", "8"))));
        Assert.True(SourceProtocols.SamePoint(Binding("a", new DataSource("mqtt", "plant/x")), Binding("b", new DataSource("mqtt", "plant/x"))));
        Assert.False(SourceProtocols.SamePoint(Binding("a", new DataSource("mqtt", "plant/x")), Binding("b", new DataSource("mqtt", "plant/y"))));
    }

    [Fact]
    public void Registry_FindsOtherParametersOfTheSamePoint()
    {
        var registry = new SourceRegistry();
        var setpoint = Binding("speed_setpoint", new DataSource("modbus", "12", access: DataAccess.ReadWrite));
        registry.Set(setpoint);
        registry.Set(Binding("speed", new DataSource("modbus", "8")));

        Assert.Empty(registry.SharingPoint(setpoint));
        Assert.Equal(["speed_setpoint"], registry.SharingPoint(Binding("speed", new DataSource("modbus", "12"))).Select(b => b.ParameterId));
    }

    private static SourceBinding Binding(string parameterId, DataSource source) => new("pump-02", "mechanical", parameterId, source);
}
