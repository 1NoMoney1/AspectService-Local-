using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;

namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Адаптер протокола MQTT: подписывается на топики устройств и превращает сообщения в измерения.
/// </summary>
public sealed class MqttDeviceAdapter : IDeviceAdapter
{
    private const int BufferCapacity = 10_000;

    private readonly MqttOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttDeviceAdapter> _logger;

    public MqttDeviceAdapter(IOptions<MqttOptions> options, TimeProvider timeProvider, ILogger<MqttDeviceAdapter> logger)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public string Protocol => "MQTT";

    public async IAsyncEnumerable<DeviceReading> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Если потребитель не успевает, старые измерения вытесняются новыми.
        var readings = Channel.CreateBounded<DeviceReading>(new BoundedChannelOptions(BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        var factory = new MqttClientFactory();
        using var client = factory.CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e =>
        {
            if (TryConvert(e.ApplicationMessage, out var reading))
                readings.Writer.TryWrite(reading);
            return Task.CompletedTask;
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var connection = MaintainConnectionAsync(client, factory, stop.Token);
        try
        {
            await foreach (var reading in readings.Reader.ReadAllAsync(cancellationToken))
                yield return reading;
        }
        finally
        {
            stop.Cancel();
            await connection;
            await DisconnectAsync(client);
        }
    }

    private async Task MaintainConnectionAsync(IMqttClient client, MqttClientFactory factory, CancellationToken cancellationToken)
    {
        var clientOptions = factory.CreateClientOptionsBuilder()
            .WithTcpServer(_options.Host, _options.Port)
            .WithClientId($"aspect-service-{Guid.NewGuid():N}")
            .WithCleanSession()
            .WithTimeout(TimeSpan.FromSeconds(10))
            .Build();
        var filters = _options.Devices.Count > 0
            ? _options.Devices.Select(device => MqttTopics.Filter(_options.TopicPrefix, device)).ToList()
            : [MqttTopics.Filter(_options.TopicPrefix)];
        var subscribeBuilder = factory.CreateSubscribeOptionsBuilder();
        foreach (var topicFilter in filters)
            subscribeBuilder.WithTopicFilter(filter => filter.WithTopic(topicFilter));
        var subscribeOptions = subscribeBuilder.Build();

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                try
                {
                    await client.ConnectAsync(clientOptions, cancellationToken);
                    await client.SubscribeAsync(subscribeOptions, cancellationToken);
                    _logger.LogInformation(
                        "Подключено к брокеру MQTT {Host}:{Port}, подписка на {Filter}",
                        _options.Host, _options.Port, string.Join(", ", filters));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "Не удалось подключиться к брокеру MQTT {Host}:{Port}: {Error}. Повтор через {Delay}",
                        _options.Host, _options.Port, ex.Message, _options.ReconnectDelay);
                }
            }

            try
            {
                await Task.Delay(_options.ReconnectDelay, _timeProvider, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private bool TryConvert(MqttApplicationMessage message, out DeviceReading reading)
    {
        reading = default;

        if (!MqttTopics.TryParse(_options.TopicPrefix, message.Topic, out var deviceId, out var aspectId, out var parameterId))
        {
            _logger.LogDebug("Топик {Topic} не соответствует схеме, сообщение пропущено", message.Topic);
            return false;
        }

        if (!ReadingPayload.TryParse(message.Payload, out var value, out var timestamp))
        {
            _logger.LogWarning("Некорректные данные в топике {Topic}, сообщение пропущено", message.Topic);
            return false;
        }

        reading = new DeviceReading(deviceId, aspectId, parameterId, value, timestamp ?? _timeProvider.GetUtcNow());
        return true;
    }

    private async Task DisconnectAsync(IMqttClient client)
    {
        if (!client.IsConnected)
            return;

        try
        {
            await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ошибка при отключении от брокера MQTT");
        }
    }
}
