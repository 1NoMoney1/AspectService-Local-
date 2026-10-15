using System.Buffers;
using System.Text;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Tests;

/// <summary>Шина узла распределённой системы на встроенном брокере.</summary>
public class MqttBusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task RetainedMessage_ReachesNodeThatSubscribesLater()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);

        using var publisher = Bus(options, "publisher");
        await publisher.StartAsync(CancellationToken.None);
        await WaitAsync(() => publisher.IsConnected, "подключение издателя");
        await publisher.PublishAsync("aspect/twins/pump-01/values/current", """{"value":22.1}""", retain: true);

        // Подписчик подключается после публикации и всё равно получает последнее значение.
        using var subscriber = Bus(options, "subscriber");
        var received = new TaskCompletionSource<(string Topic, string Payload)>();
        subscriber.Subscribe("aspect/twins/+/values/+", (topic, payload) => received.TrySetResult((topic, Text(payload))));
        await subscriber.StartAsync(CancellationToken.None);

        var message = await received.Task.WaitAsync(Timeout);
        Assert.Equal(("aspect/twins/pump-01/values/current", """{"value":22.1}"""), message);

        await subscriber.StopAsync(CancellationToken.None);
        await publisher.StopAsync(CancellationToken.None);
        await broker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StoppedNode_PublishesItsWill()
    {
        var options = Options(TestEnvironment.FreeTcpPort());
        using var broker = new EmbeddedMqttBroker(options, NullLogger<EmbeddedMqttBroker>.Instance);
        await broker.StartAsync(CancellationToken.None);

        using var observer = Bus(options, "observer");
        var states = new List<string>();
        var offline = new TaskCompletionSource();
        observer.Subscribe("aspect/nodes/+", (_, payload) =>
        {
            lock (states)
                states.Add(Text(payload));
            if (Text(payload) == "offline")
                offline.TrySetResult();
        });
        await observer.StartAsync(CancellationToken.None);

        // Встроенный брокер (MQTTnet) может потерять retained-сообщение, если подписка и публикация
        // приходят одновременно: узлы поэтому повторяют объявления, а здесь узел ждёт подписчика.
        await WaitAsync(() => observer.IsConnected, "подключение наблюдателя");
        await Task.Delay(100);

        using var node = Bus(options, "node", willTopic: "aspect/nodes/node", willPayload: "offline");
        node.OnConnected(token => node.PublishAsync("aspect/nodes/node", "online", retain: true, cancellationToken: token));
        await node.StartAsync(CancellationToken.None);
        await WaitAsync(() => { lock (states) return states.Contains("online"); }, "объявление узла");

        await node.StopAsync(CancellationToken.None);
        await node.StopAsync(CancellationToken.None); // повторная остановка допустима

        await offline.Task.WaitAsync(Timeout);
        await observer.StopAsync(CancellationToken.None);
        await broker.StopAsync(CancellationToken.None);
    }

    private static MqttBus Bus(IOptions<MqttOptions> options, string clientId, string? willTopic = null, string? willPayload = null) =>
        new(options, new MqttBusSettings(clientId, PersistentSession: false, willTopic, willPayload), TimeProvider.System, NullLogger<MqttBus>.Instance);

    private static IOptions<MqttOptions> Options(int port) => Microsoft.Extensions.Options.Options.Create(new MqttOptions
    {
        Host = "127.0.0.1",
        Port = port,
        EmbeddedBroker = true,
        ReconnectDelay = TimeSpan.FromMilliseconds(100),
    });

    private static string Text(ReadOnlySequence<byte> payload) => Encoding.UTF8.GetString(payload);

    private static async Task WaitAsync(Func<bool> condition, string description)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Не дождались: {description}");
            await Task.Delay(50);
        }
    }
}
