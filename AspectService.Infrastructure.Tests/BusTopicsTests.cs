using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Mqtt;

namespace AspectService.Infrastructure.Tests;

public class BusTopicsTests
{
    [Fact]
    public void TwinParameter_BuildAndParse_AreSymmetric()
    {
        var topic = BusTopics.TwinParameter("aspect/", "pump-01", BusTopics.Values, "active_power");

        Assert.Equal("aspect/twins/pump-01/values/active_power", topic);
        Assert.True(BusTopics.TryParseTwinParameter("aspect", topic, out var twin, out var kind, out var parameter));
        Assert.Equal(("pump-01", "values", "active_power"), (twin, kind, parameter));
        Assert.Equal("aspect/twins/pump-01/settings/+", BusTopics.TwinParameters("aspect", "pump-01", BusTopics.Settings));
        Assert.Equal("aspect/twins/+/history/+", BusTopics.AllTwinParameters("aspect", BusTopics.History));
    }

    [Fact]
    public void NodeAndSimulatorTopics_AreParsed()
    {
        Assert.True(BusTopics.TryParseNode("aspect", BusTopics.Node("aspect", "twin-pump-01"), out var node));
        Assert.Equal("twin-pump-01", node);
        Assert.True(BusTopics.TryParseSimulatorFault("aspect", BusTopics.SimulatorFault("aspect", "pump-02"), out var device));
        Assert.Equal("pump-02", device);
        Assert.Equal("aspect/nodes/+", BusTopics.AllNodes("aspect"));
    }

    [Theory]
    [InlineData("aspect/twins/pump-01/values")]
    [InlineData("aspect/twins/pump-01/values/current/extra")]
    [InlineData("aspect/twins//values/current")]
    [InlineData("other/twins/pump-01/values/current")]
    [InlineData("aspect/devices/pump-01/electrical/current")]
    public void TryParseTwinParameter_RejectsOtherTopics(string topic)
    {
        Assert.False(BusTopics.TryParseTwinParameter("aspect", topic, out _, out _, out _));
    }

    [Fact]
    public void ServiceTopics_DoNotOverlapDeviceTopics()
    {
        // Адаптер устройств подписан на aspect/devices/+/+/+ и не должен получать служебные сообщения.
        var filter = MqttTopics.Filter("aspect/devices");
        foreach (var topic in new[]
                 {
                     BusTopics.TwinParameter("aspect", "pump-01", BusTopics.Values, "current"),
                     BusTopics.Node("aspect", "devices"),
                     BusTopics.SimulatorFault("aspect", "pump-01"),
                 })
            Assert.NotEqual(MQTTnet.MqttTopicFilterCompareResult.IsMatch, MQTTnet.MqttTopicFilterComparer.Compare(topic, filter));

        Assert.Equal("aspect/devices/pump-01/+/+", MqttTopics.Filter("aspect/devices", "pump-01"));
    }
}
