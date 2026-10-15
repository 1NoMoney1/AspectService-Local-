using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MQTTnet;

namespace AspectService.Infrastructure.Tests;

/// <summary>
/// Симулятор → брокер MQTT → адаптер → двойник. Используется встроенный брокер на свободном порту.
/// </summary>
public class MqttEndToEndTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task SimulatorReadings_ReachTwinThroughMqtt()
    {
        var port = TestEnvironment.FreeTcpPort();
        using var host = CreateHost(new Dictionary<string, string?>
        {
            ["Mqtt:Host"] = "localhost",
            ["Mqtt:Port"] = port.ToString(),
            ["Mqtt:EmbeddedBroker"] = "true",
            ["Mqtt:ReconnectDelay"] = "00:00:00.100",
            ["Simulator:Interval"] = "00:00:00.050",
            ["Simulator:Seed"] = "1",
            ["ModbusSimulator:Enabled"] = "false",
        });
        await host.StartAsync();
        using var timeout = new CancellationTokenSource(Timeout);

        var model = host.Services.GetRequiredService<ITwinRepository>().Find("pump-01")!;
        var adapter = host.Services.GetServices<IDeviceAdapter>().OfType<MqttDeviceAdapter>().Single();
        var received = new HashSet<string>();

        await foreach (var reading in adapter.ReadAllAsync(timeout.Token))
        {
            Assert.Equal("pump-01", reading.DeviceId);
            Assert.Equal(reading.AspectId, model.Parametric.Aspects.Single(a => a.Parameters.Any(p => p.Id == reading.ParameterId)).Id);

            model.Parametric.ApplyReading(reading.ParameterId, reading.Value, reading.Timestamp);
            received.Add(reading.ParameterId);
            if (received.Count == 6)
                break;
        }

        Assert.Equal(QualityStatus.Normal, model.Evaluate().Status);
        Assert.NotNull(model.Parametric.GetParameter("active_power").Coupling.MeasuredValue);

        await host.StopAsync();
    }

    [Fact]
    public async Task Adapter_SkipsMessagesOutsideSchemeAndInvalidPayloads()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(Timeout);

        var adapter = new MqttDeviceAdapter(options, TimeProvider.System, NullLogger<MqttDeviceAdapter>.Instance);
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var next = readings.MoveNextAsync().AsTask();

        using var publisher = await ConnectPublisherAsync(options.Value, timeout.Token);
        var before = DateTimeOffset.UtcNow;

        // Адаптер подписывается не мгновенно, поэтому сообщения повторяются, пока не придёт первое измерение.
        while (!next.IsCompleted)
        {
            await PublishAsync(publisher, "aspect/devices/pump-01/current", """{ "value": 1 }""", timeout.Token);
            await PublishAsync(publisher, "aspect/devices/pump-01/electrical/current", "not json", timeout.Token);
            await PublishAsync(publisher, "aspect/devices/pump-01/electrical/current", "{}", timeout.Token);
            await PublishAsync(publisher, "aspect/devices/pump-01/electrical/current", """{ "value": 23.5 }""", timeout.Token);
            await Task.WhenAny(next, Task.Delay(100, timeout.Token));
        }

        Assert.True(await next);
        var reading = readings.Current;
        Assert.Equal(("pump-01", "electrical", "current", 23.5), (reading.DeviceId, reading.AspectId, reading.ParameterId, reading.Value));
        Assert.InRange(reading.Timestamp, before, DateTimeOffset.UtcNow);

        await broker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Adapter_ConnectsWhenBrokerStartsLater()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var timeout = new CancellationTokenSource(Timeout);

        var adapter = new MqttDeviceAdapter(options, TimeProvider.System, NullLogger<MqttDeviceAdapter>.Instance);
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var next = readings.MoveNextAsync().AsTask();

        // Брокер ещё не запущен: адаптер должен пережить неудачные попытки подключения.
        await Task.Delay(500, timeout.Token);
        Assert.False(next.IsCompleted);

        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);
        using var publisher = await ConnectPublisherAsync(options.Value, timeout.Token);

        while (!next.IsCompleted)
        {
            await PublishAsync(publisher, "aspect/devices/pump-01/mechanical/speed", """{ "value": 1460 }""", timeout.Token);
            await Task.WhenAny(next, Task.Delay(100, timeout.Token));
        }

        Assert.True(await next);
        Assert.Equal("speed", readings.Current.ParameterId);

        await broker.StopAsync(CancellationToken.None);
    }

    private static IHost CreateHost(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.Services.AddAspectInfrastructure(builder.Configuration);
        return builder.Build();
    }

    private static IOptions<MqttOptions> Options(int port) => Microsoft.Extensions.Options.Options.Create(new MqttOptions
    {
        Host = "127.0.0.1",
        Port = port,
        EmbeddedBroker = true,
        ReconnectDelay = TimeSpan.FromMilliseconds(100),
    });

    private static async Task<IMqttClient> ConnectPublisherAsync(MqttOptions options, CancellationToken cancellationToken)
    {
        var client = new MqttClientFactory().CreateMqttClient();
        var clientOptions = new MqttClientOptionsBuilder().WithTcpServer(options.Host, options.Port).Build();
        await client.ConnectAsync(clientOptions, cancellationToken);
        return client;
    }

    private static Task PublishAsync(IMqttClient client, string topic, string payload, CancellationToken cancellationToken) =>
        client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).Build(), cancellationToken);
}
