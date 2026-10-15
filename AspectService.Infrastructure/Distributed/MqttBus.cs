using System.Buffers;
using System.Threading.Channels;
using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace AspectService.Infrastructure.Distributed;

/// <summary>Параметры подключения узла к шине.</summary>
/// <param name="ClientId">Идентификатор клиента MQTT; у каждого узла свой.</param>
/// <param name="PersistentSession">
/// Сохранять сессию на брокере: пока узел отключён, брокер копит адресованные ему сообщения QoS 1.
/// </param>
/// <param name="WillTopic">Топик сообщения, которое брокер опубликует при обрыве связи (LWT).</param>
/// <param name="WillPayload">Сообщение LWT; публикуется с флагом retain.</param>
public sealed record MqttBusSettings(string ClientId, bool PersistentSession, string? WillTopic, string? WillPayload);

/// <summary>
/// Подключение узла распределённой системы к брокеру MQTT: одно на процесс. Восстанавливает связь
/// после обрыва, заново оформляет подписки и вызывает обработчики <see cref="OnConnected"/>, чтобы узел
/// опубликовал своё состояние. При остановке публикует сообщение LWT сам, ведь при штатном
/// отключении брокер его не отправляет.
/// </summary>
public sealed class MqttBus : IHostedService, IDisposable
{
    private const int OutgoingCapacity = 10_000;

    private readonly MqttOptions _options;
    private readonly MqttBusSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttBus> _logger;
    private readonly MqttClientFactory _factory = new();
    private readonly IMqttClient _client;
    private readonly object _gate = new();
    private readonly List<Subscription> _subscriptions = new();
    private readonly List<Func<CancellationToken, Task>> _connectedHandlers = new();

    // Если отправка не успевает, старые сообщения вытесняются новыми.
    private readonly Channel<MqttApplicationMessage> _outgoing = Channel.CreateBounded<MqttApplicationMessage>(
        new BoundedChannelOptions(OutgoingCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private CancellationTokenSource? _stopping;
    private CancellationToken _stoppingToken;
    private Task _connection = Task.CompletedTask;
    private Task _sender = Task.CompletedTask;

    public MqttBus(IOptions<MqttOptions> options, MqttBusSettings settings, TimeProvider timeProvider, ILogger<MqttBus> logger)
    {
        _options = options.Value;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
        _client = _factory.CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += e =>
        {
            Dispatch(e.ApplicationMessage);
            return Task.CompletedTask;
        };
    }

    public bool IsConnected => _client.IsConnected;

    /// <summary>
    /// Подписка на топики по фильтру. Действует до остановки и восстанавливается после переподключения;
    /// retained-сообщения по фильтру приходят сразу после подписки.
    /// </summary>
    /// <param name="handler">Получает топик и данные сообщения; вызывается последовательно, должен быть быстрым.</param>
    public void Subscribe(string filter, Action<string, ReadOnlySequence<byte>> handler, MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce)
    {
        var subscription = new Subscription(filter, qos, handler);
        lock (_gate)
            _subscriptions.Add(subscription);

        if (_client.IsConnected)
            _ = SubscribeSafelyAsync([subscription]);
    }

    /// <summary>
    /// Обработчик, который вызывается после каждого подключения к брокеру, когда подписки уже оформлены.
    /// Если связь уже есть, он вызывается и сразу.
    /// </summary>
    public void OnConnected(Func<CancellationToken, Task> handler)
    {
        lock (_gate)
            _connectedHandlers.Add(handler);

        if (_client.IsConnected)
            _ = RunSafelyAsync(handler, _stoppingToken);
    }

    /// <summary>Публикует сообщение и ждёт подтверждения брокера (для QoS 1).</summary>
    /// <exception cref="InvalidOperationException">Нет связи с брокером или брокер не принял сообщение.</exception>
    public async Task PublishAsync(
        string topic,
        string payload,
        bool retain = false,
        MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce,
        CancellationToken cancellationToken = default)
    {
        if (!_client.IsConnected)
            throw new InvalidOperationException($"Нет связи с брокером MQTT {_options.Host}:{_options.Port}.");

        var result = await _client.PublishAsync(Message(topic, payload, retain, qos), cancellationToken);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Брокер MQTT не принял сообщение в топик {topic}: {result.ReasonCode}.");
    }

    /// <summary>
    /// Ставит сообщение в очередь на отправку и сразу возвращает управление. Без связи с брокером
    /// сообщение отбрасывается: состояние узла публикуется заново после переподключения.
    /// </summary>
    public void Post(string topic, string payload, bool retain = false, MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce)
    {
        if (_client.IsConnected)
            _outgoing.Writer.TryWrite(Message(topic, payload, retain, qos));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopping = new CancellationTokenSource();
        _stoppingToken = _stopping.Token;
        _connection = MaintainConnectionAsync(_stoppingToken);
        _sender = SendAsync(_stoppingToken);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Хост может вызвать остановку повторно; шина останавливается один раз.
        if (Interlocked.Exchange(ref _stopping, null) is not { } stopping)
            return;

        stopping.Cancel();
        await Task.WhenAll(_connection, _sender);
        stopping.Dispose();

        if (!_client.IsConnected)
            return;

        try
        {
            if (_settings.WillTopic is { } topic && _settings.WillPayload is { } payload)
                await PublishAsync(topic, payload, retain: true, MqttQualityOfServiceLevel.AtLeastOnce, cancellationToken);
            await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ошибка при отключении от брокера MQTT");
        }
    }

    public void Dispose() => _client.Dispose();

    private async Task MaintainConnectionAsync(CancellationToken cancellationToken)
    {
        var builder = _factory.CreateClientOptionsBuilder()
            .WithTcpServer(_options.Host, _options.Port)
            .WithClientId(_settings.ClientId)
            .WithCleanStart(!_settings.PersistentSession)
            .WithTimeout(TimeSpan.FromSeconds(10));
        if (_settings.PersistentSession)
            builder.WithSessionExpiryInterval((uint)TimeSpan.FromDays(1).TotalSeconds);
        if (_settings.WillTopic is { } willTopic && _settings.WillPayload is { } willPayload)
            builder.WithWillTopic(willTopic).WithWillPayload(willPayload).WithWillRetain(true).WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);
        var clientOptions = builder.Build();

        // Журнал: по одному сообщению на каждое изменение состояния связи.
        var reported = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!_client.IsConnected)
            {
                try
                {
                    await _client.ConnectAsync(clientOptions, cancellationToken);

                    List<Subscription> subscriptions;
                    List<Func<CancellationToken, Task>> handlers;
                    lock (_gate)
                        (subscriptions, handlers) = (_subscriptions.ToList(), _connectedHandlers.ToList());

                    if (subscriptions.Count > 0)
                        await SubscribeAsync(subscriptions, cancellationToken);

                    _logger.LogInformation("Узел {ClientId} подключён к брокеру MQTT {Host}:{Port}", _settings.ClientId, _options.Host, _options.Port);
                    reported = false;

                    foreach (var handler in handlers)
                        await RunSafelyAsync(handler, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (!reported)
                        _logger.LogWarning(
                            "Нет связи с брокером MQTT {Host}:{Port}: {Error}. Повтор каждые {Delay}",
                            _options.Host, _options.Port, ex.Message, _options.ReconnectDelay);
                    reported = true;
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

    private async Task SendAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    await _client.PublishAsync(message, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogDebug("Сообщение в топик {Topic} не отправлено: {Error}", message.Topic, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private Task SubscribeAsync(IReadOnlyList<Subscription> subscriptions, CancellationToken cancellationToken)
    {
        var builder = _factory.CreateSubscribeOptionsBuilder();
        foreach (var subscription in subscriptions)
            builder.WithTopicFilter(filter => filter.WithTopic(subscription.Filter).WithQualityOfServiceLevel(subscription.Qos));
        return _client.SubscribeAsync(builder.Build(), cancellationToken);
    }

    private async Task SubscribeSafelyAsync(IReadOnlyList<Subscription> subscriptions)
    {
        try
        {
            await SubscribeAsync(subscriptions, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Подписка будет оформлена при следующем подключении.
            _logger.LogDebug("Подписка на {Filter} не оформлена: {Error}", subscriptions[0].Filter, ex.Message);
        }
    }

    private async Task RunSafelyAsync(Func<CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        try
        {
            await handler(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Связь могла оборваться во время публикации состояния; оно будет опубликовано при следующем подключении.
            _logger.LogWarning("Ошибка обработчика подключения к брокеру MQTT: {Error}", ex.Message);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Dispatch(MqttApplicationMessage message)
    {
        // Пустое retained-сообщение означает удаление сохранённого значения - обрабатывать нечего.
        if (message.Payload.IsEmpty)
            return;

        List<Subscription> subscriptions;
        lock (_gate)
            subscriptions = _subscriptions.ToList();

        foreach (var subscription in subscriptions)
        {
            if (MqttTopicFilterComparer.Compare(message.Topic, subscription.Filter) != MqttTopicFilterCompareResult.IsMatch)
                continue;

            try
            {
                subscription.Handler(message.Topic, message.Payload);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ошибка обработки сообщения из топика {Topic}", message.Topic);
            }
        }
    }

    private MqttApplicationMessage Message(string topic, string payload, bool retain, MqttQualityOfServiceLevel qos) =>
        _factory.CreateApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithRetainFlag(retain)
            .WithQualityOfServiceLevel(qos)
            .Build();

    private sealed record Subscription(string Filter, MqttQualityOfServiceLevel Qos, Action<string, ReadOnlySequence<byte>> Handler);
}
