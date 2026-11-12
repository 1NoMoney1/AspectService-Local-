using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Coupling;
using AspectService.Infrastructure.Sources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Адаптер (драйвер) протокола MQTT: подписывается на топики точек данных, к которым привязаны параметры
/// (<see cref="SourceRegistry"/>), и превращает сообщения в измерения. Если привязка меняется через REST API,
/// подписки перестраиваются без перезапуска. Команда в точку данных публикуется в её топик с окончанием
/// <c>/set</c> (<see cref="MqttTopics.Command"/>).
/// </summary>
/// <remarks>
/// На узле двойников распределённой системы (<see cref="MqttOptions.ViaGateway"/>) адаптер обслуживает и точки
/// других протоколов: их значения публикует шлюз сбора в топики по схеме <see cref="MqttTopics"/>, туда же
/// с окончанием <c>/set</c> уходят команды.
/// </remarks>
public sealed class MqttDeviceAdapter : IDeviceAdapter
{
    private const int BufferCapacity = 10_000;

    private readonly MqttOptions _options;
    private readonly SourceRegistry _sources;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttDeviceAdapter> _logger;
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);

    private volatile ILookup<string, SourceBinding> _routes = Array.Empty<SourceBinding>().ToLookup(_ => "");
    private HashSet<string> _subscribed = new();
    private volatile IMqttClient? _client;

    public MqttDeviceAdapter(IOptions<MqttOptions> options, SourceRegistry sources, TimeProvider timeProvider, ILogger<MqttDeviceAdapter> logger)
    {
        _options = options.Value;
        _sources = sources;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public string Protocol => "MQTT";

    public bool Serves(DataSource source) => source.Protocol == SourceProtocols.Mqtt || _options.ViaGateway;

    /// <summary>
    /// Топик нельзя проверить заранее: устройство может начать публиковать в него позже. Точки других протоколов
    /// на узле двойников проверяет шлюз сбора: он сообщает об ошибке в своём журнале.
    /// </summary>
    public Task CheckAsync(string twinId, DataSource source, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Топик, из которого приходят значения точки данных.</summary>
    public string Topic(string twinId, string aspectId, string parameterId, DataSource source) =>
        source.Protocol == SourceProtocols.Mqtt ? source.Address : MqttTopics.Build(_options.TopicPrefix, twinId, aspectId, parameterId);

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
            foreach (var reading in Convert(e.ApplicationMessage))
                readings.Writer.TryWrite(reading);
            return Task.CompletedTask;
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void OnSourcesChanged(string twinId, string parameterId) => _ = SynchronizeAsync(client, stop.Token);
        _routes = Routes();
        _sources.Changed += OnSourcesChanged;

        var connection = MaintainConnectionAsync(client, factory, stop.Token);
        try
        {
            await foreach (var reading in readings.Reader.ReadAllAsync(cancellationToken))
                yield return reading;
        }
        finally
        {
            _sources.Changed -= OnSourcesChanged;
            _client = null;
            stop.Cancel();
            await connection;
            await DisconnectAsync(client);
        }
    }

    /// <summary>Публикует новое значение в топик команды точки данных (QoS 1).</summary>
    public async Task WriteAsync(DeviceCommand command, CancellationToken cancellationToken)
    {
        if (_client is not { IsConnected: true } client)
            throw new DeviceCommandException($"Нет связи с брокером MQTT {_options.Host}:{_options.Port}.");

        var topic = MqttTopics.Command(Topic(command.TwinId, command.AspectId, command.ParameterId, command.Source));
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(new ReadingPayload(ToPoint(command.Value, command.Source), _timeProvider.GetUtcNow()).ToJson())
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        try
        {
            await client.PublishAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new DeviceCommandException($"Команда в топик {topic} не опубликована: {ex.Message}", ex);
        }
    }

    private ILookup<string, SourceBinding> Routes() =>
        _sources.All
            .Where(b => Serves(b.Source))
            .ToLookup(b => Topic(b.TwinId, b.AspectId, b.ParameterId, b.Source));

    private async Task MaintainConnectionAsync(IMqttClient client, MqttClientFactory factory, CancellationToken cancellationToken)
    {
        var clientOptions = factory.CreateClientOptionsBuilder()
            .WithTcpServer(_options.Host, _options.Port)
            .WithClientId($"aspect-service-{Guid.NewGuid():N}")
            .WithCleanSession()
            .WithTimeout(TimeSpan.FromSeconds(10))
            .Build();

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                try
                {
                    _client = null;
                    await client.ConnectAsync(clientOptions, cancellationToken);
                    // Сессия чистая: после переподключения подписки оформляются заново.
                    await _subscriptionGate.WaitAsync(cancellationToken);
                    _subscribed = new HashSet<string>();
                    _subscriptionGate.Release();
                    await SynchronizeAsync(client, cancellationToken);
                    _client = client;
                    _logger.LogInformation(
                        "Подключено к брокеру MQTT {Host}:{Port}, подписка на {Count} топиков точек данных",
                        _options.Host, _options.Port, _subscribed.Count);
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

    /// <summary>Приводит подписки клиента в соответствие с таблицей привязок.</summary>
    private async Task SynchronizeAsync(IMqttClient client, CancellationToken cancellationToken)
    {
        try
        {
            await _subscriptionGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            var routes = Routes();
            _routes = routes;
            if (!client.IsConnected)
                return;

            var wanted = routes.Select(g => g.Key).ToHashSet();
            var added = wanted.Except(_subscribed).ToList();
            var removed = _subscribed.Except(wanted).ToList();

            if (added.Count > 0)
            {
                var subscribe = new MqttClientSubscribeOptionsBuilder();
                foreach (var topic in added)
                    subscribe.WithTopicFilter(filter => filter.WithTopic(topic));
                await client.SubscribeAsync(subscribe.Build(), cancellationToken);
            }

            if (removed.Count > 0)
            {
                var unsubscribe = new MqttClientUnsubscribeOptionsBuilder();
                foreach (var topic in removed)
                    unsubscribe.WithTopicFilter(topic);
                await client.UnsubscribeAsync(unsubscribe.Build(), cancellationToken);
            }

            _subscribed = wanted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Подписки будут оформлены заново после переподключения.
            _logger.LogWarning("Подписки MQTT не обновлены: {Error}", ex.Message);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    private IEnumerable<DeviceReading> Convert(MqttApplicationMessage message)
    {
        var bindings = _routes[message.Topic].ToList();
        if (bindings.Count == 0)
            yield break;

        if (!ReadingPayload.TryParse(message.Payload, out var value, out var timestamp))
        {
            _logger.LogWarning("Некорректные данные в топике {Topic}, сообщение пропущено", message.Topic);
            yield break;
        }

        foreach (var binding in bindings)
            yield return new DeviceReading(binding.TwinId, binding.AspectId, binding.ParameterId, FromPoint(value, binding.Source), timestamp ?? _timeProvider.GetUtcNow());
    }

    // Масштаб точки другого протокола применяет шлюз сбора: в топиках по схеме идут значения параметра.
    private static double FromPoint(double value, DataSource source) => source.Protocol == SourceProtocols.Mqtt ? value * source.Scale : value;

    private static double ToPoint(double value, DataSource source) => source.Protocol == SourceProtocols.Mqtt ? value / source.Scale : value;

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
