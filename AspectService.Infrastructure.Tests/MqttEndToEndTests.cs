using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Sources;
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
            if (received.Count == 7)
                break;
        }

        Assert.Equal(QualityStatus.Normal, model.Evaluate().Status);
        Assert.NotNull(model.Parametric.GetParameter("active_power").Coupling.MeasuredValue);

        await host.StopAsync();
    }

    [Fact]
    public async Task Adapter_SkipsTopicsWithoutBindingAndInvalidPayloads()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(Timeout);

        var adapter = Adapter(options, Pump01Sources());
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

        var adapter = Adapter(options, Pump01Sources());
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

    [Fact]
    public async Task Adapter_ReadsAnyBoundTopic_AndFollowsBindingChanges()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(Timeout);

        // Устройство стороннего производителя со своей схемой топиков.
        var sources = new SourceRegistry();
        sources.Set(new SourceBinding("pump-01", "thermal", "winding_temperature", new DataSource("mqtt", "plant/line1/motor7/temp")));
        var adapter = Adapter(options, sources);
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        using var publisher = await ConnectPublisherAsync(options.Value, timeout.Token);

        var reading = await NextAsync(readings, publisher, "plant/line1/motor7/temp", 75, timeout.Token);
        Assert.Equal(("pump-01", "thermal", "winding_temperature", 75.0), (reading.DeviceId, reading.AspectId, reading.ParameterId, reading.Value));

        // Привязка изменена через API: старый топик больше не читается, новый читается без перезапуска.
        sources.Set(new SourceBinding("pump-01", "thermal", "winding_temperature", new DataSource("mqtt", "plant/line1/motor7/temperature")));
        reading = await NextAsync(readings, publisher, "plant/line1/motor7/temperature", 76, timeout.Token, staleTopic: "plant/line1/motor7/temp");
        Assert.Equal(76, reading.Value);

        await broker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Adapter_ViaGateway_ReadsOtherProtocolsFromSchemeTopics_AndSendsCommandsThere()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        options.Value.ViaGateway = true;
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(Timeout);

        var setpoint = new DataSource("modbus", "12", "pump-02", DataAccess.ReadWrite);
        var sources = new SourceRegistry();
        sources.Set(new SourceBinding("pump-02", "mechanical", "speed_setpoint", setpoint));
        var adapter = Adapter(options, sources);
        Assert.True(adapter.Serves(setpoint));

        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        using var publisher = await ConnectPublisherAsync(options.Value, timeout.Token);
        var reading = await NextAsync(readings, publisher, "aspect/devices/pump-02/mechanical/speed_setpoint", 1460, timeout.Token);
        Assert.Equal("speed_setpoint", reading.ParameterId);

        var commands = await SubscribeAsync(publisher, "aspect/devices/pump-02/mechanical/speed_setpoint/set", timeout.Token);
        await adapter.WriteAsync(new DeviceCommand("pump-02", "mechanical", "speed_setpoint", setpoint, 1300), timeout.Token);

        var payload = await commands.Task.WaitAsync(timeout.Token);
        Assert.Contains("\"value\":1300", payload);

        await broker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Adapter_RejectsCommandWithoutBrokerConnection()
    {
        var adapter = Adapter(Options(TestEnvironment.FreeTcpPort()), Pump01Sources());
        var source = new DataSource("mqtt", "aspect/devices/pump-01/mechanical/speed_setpoint", access: DataAccess.ReadWrite);

        await Assert.ThrowsAsync<DeviceCommandException>(
            () => adapter.WriteAsync(new DeviceCommand("pump-01", "mechanical", "speed_setpoint", source, 1200), CancellationToken.None));
    }

    [Fact]
    public async Task SimulatorAcceptsSetpointCommand_AndReportsIt()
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

        var adapter = host.Services.GetServices<IDeviceAdapter>().OfType<MqttDeviceAdapter>().Single();
        var source = host.Services.GetRequiredService<SourceRegistry>().TryFind("pump-01", "speed_setpoint", out var binding)
            ? binding.Source
            : throw new InvalidOperationException("Уставка pump-01 не привязана.");
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

        // Команда уходит, как только адаптер подключился; симулятор подписывается на неё при подключении.
        double? reported = null;
        while (reported != 1250 && await readings.MoveNextAsync())
        {
            if (readings.Current.ParameterId != "speed_setpoint")
                continue;
            reported = readings.Current.Value;
            if (reported != 1250)
                await adapter.WriteAsync(new DeviceCommand("pump-01", "mechanical", "speed_setpoint", source, 1250), timeout.Token);
        }

        Assert.Equal(1250, reported);
        await host.StopAsync();
    }

    private static MqttDeviceAdapter Adapter(IOptions<MqttOptions> options, SourceRegistry sources) =>
        new(options, sources, TimeProvider.System, NullLogger<MqttDeviceAdapter>.Instance);

    private static SourceRegistry Pump01Sources() =>
        SourceRegistry.FromModels([TwinDocumentLoader.LoadFile(TestEnvironment.PumpMotorFile)]);

    /// <summary>Публикует значение, пока адаптер не выдаст измерение из этого топика (подписка оформляется не мгновенно).</summary>
    private static async Task<DeviceReading> NextAsync(
        IAsyncEnumerator<DeviceReading> readings,
        IMqttClient publisher,
        string topic,
        double value,
        CancellationToken cancellationToken,
        string? staleTopic = null)
    {
        while (true)
        {
            var next = readings.MoveNextAsync().AsTask();
            while (!next.IsCompleted)
            {
                if (staleTopic is not null)
                    await PublishAsync(publisher, staleTopic, """{ "value": -1 }""", cancellationToken);
                await PublishAsync(publisher, topic, $$"""{ "value": {{value}} }""", cancellationToken);
                await Task.WhenAny(next, Task.Delay(100, cancellationToken));
            }

            Assert.True(await next);
            Assert.NotEqual(-1, readings.Current.Value);
            if (readings.Current.Value == value)
                return readings.Current;
        }
    }

    private static async Task<TaskCompletionSource<string>> SubscribeAsync(IMqttClient client, string topic, CancellationToken cancellationToken)
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ApplicationMessageReceivedAsync += e =>
        {
            if (e.ApplicationMessage.Topic == topic)
                received.TrySetResult(e.ApplicationMessage.ConvertPayloadToString());
            return Task.CompletedTask;
        };
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topic).Build(), cancellationToken);
        return received;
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
