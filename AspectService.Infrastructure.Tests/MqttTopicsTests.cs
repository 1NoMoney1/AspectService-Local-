using System.Buffers;
using System.Text;
using AspectService.Infrastructure.Mqtt;

namespace AspectService.Infrastructure.Tests;

public class MqttTopicsTests
{
    [Fact]
    public void Build_And_TryParse_AreSymmetric()
    {
        var topic = MqttTopics.Build("aspect/devices/", "pump-01", "electrical", "current");

        Assert.Equal("aspect/devices/pump-01/electrical/current", topic);
        Assert.True(MqttTopics.TryParse("aspect/devices", topic, out var device, out var aspect, out var parameter));
        Assert.Equal(("pump-01", "electrical", "current"), (device, aspect, parameter));
    }

    [Fact]
    public void Filter_MatchesAllParametersOfAllDevices()
    {
        Assert.Equal("aspect/devices/+/+/+", MqttTopics.Filter("aspect/devices"));
    }

    [Theory]
    [InlineData("other/pump-01/electrical/current")]
    [InlineData("aspect/devices/pump-01/current")]
    [InlineData("aspect/devices/pump-01/electrical/current/extra")]
    [InlineData("aspect/devices/pump-01//current")]
    [InlineData("aspect/devicesX/pump-01/electrical/current")]
    public void TryParse_RejectsTopicsOutsideScheme(string topic)
    {
        Assert.False(MqttTopics.TryParse("aspect/devices", topic, out _, out _, out _));
    }

    [Fact]
    public void Payload_RoundTrips()
    {
        var json = new ReadingPayload(22.4, TestEnvironment.T0).ToJson();

        Assert.Equal("""{"value":22.4,"timestamp":"2026-09-28T12:00:00+00:00"}""", json);
        Assert.True(ReadingPayload.TryParse(Utf8(json), out var value, out var timestamp));
        Assert.Equal(22.4, value);
        Assert.Equal(TestEnvironment.T0, timestamp);
    }

    [Fact]
    public void Payload_TimestampIsOptional()
    {
        Assert.True(ReadingPayload.TryParse(Utf8("""{ "value": 1.5 }"""), out var value, out var timestamp));
        Assert.Equal(1.5, value);
        Assert.Null(timestamp);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "value": "high" }""")]
    [InlineData("null")]
    public void Payload_RejectsInvalidData(string json)
    {
        Assert.False(ReadingPayload.TryParse(Utf8(json), out _, out _));
    }

    private static ReadOnlySequence<byte> Utf8(string text) => new(Encoding.UTF8.GetBytes(text));
}
