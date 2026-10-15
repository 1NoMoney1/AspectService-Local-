using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;

namespace AspectService.Infrastructure.Simulation;

/// <summary>
/// Симулируемое устройство: с заданным периодом снимает показания с <see cref="PumpMotorModel"/>
/// и публикует их в брокер MQTT, как это делал бы контроллер реального двигателя.
/// </summary>
public sealed class PumpMotorSimulator : BackgroundService, ISimulatedDevice
{
    private readonly object _sync = new();
    private readonly SimulatorOptions _options;
    private readonly MqttOptions _mqtt;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PumpMotorSimulator> _logger;
    private readonly PumpMotorModel _model;

    public PumpMotorSimulator(
        IOptions<SimulatorOptions> options,
        IOptions<MqttOptions> mqtt,
        TimeProvider timeProvider,
        ILogger<PumpMotorSimulator> logger)
    {
        _options = options.Value;
        _mqtt = mqtt.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _model = new PumpMotorModel(_options.Seed);
    }

    public string DeviceId => _options.DeviceId;

    public string Protocol => "MQTT";

    public bool Enabled => _options.Enabled;

    public PumpMotorFault Fault
    {
        get
        {
            lock (_sync)
                return _model.Fault;
        }
    }

    public void SetFault(PumpMotorFault fault)
    {
        lock (_sync)
            _model.Fault = fault;
        _logger.LogInformation("Симулятор {DeviceId}: неисправность {Fault}", DeviceId, fault);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Симулятор выключен");
            return;
        }

        var factory = new MqttClientFactory();
        using var client = factory.CreateMqttClient();
        var clientOptions = factory.CreateClientOptionsBuilder()
            .WithTcpServer(_mqtt.Host, _mqtt.Port)
            .WithClientId($"simulator-{DeviceId}-{Guid.NewGuid():N}")
            .WithCleanSession()
            .WithTimeout(TimeSpan.FromSeconds(10))
            .Build();

        using var timer = new PeriodicTimer(_options.Interval, _timeProvider);
        var nextConnectAttempt = DateTimeOffset.MinValue;

        try
        {
            do
            {
                IReadOnlyList<SimulatedReading> readings;
                lock (_sync)
                    readings = _model.Step(_options.Interval);

                // Устройство работает и без связи: показания, снятые без подключения, теряются.
                if (!client.IsConnected)
                {
                    var now = _timeProvider.GetUtcNow();
                    if (now < nextConnectAttempt)
                        continue;

                    nextConnectAttempt = now + _mqtt.ReconnectDelay;
                    if (!await TryConnectAsync(client, clientOptions, stoppingToken))
                        continue;
                }

                await PublishAsync(client, factory, readings, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> TryConnectAsync(IMqttClient client, MqttClientOptions clientOptions, CancellationToken cancellationToken)
    {
        try
        {
            await client.ConnectAsync(clientOptions, cancellationToken);
            _logger.LogInformation("Симулятор {DeviceId} подключён к брокеру MQTT {Host}:{Port}", DeviceId, _mqtt.Host, _mqtt.Port);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Симулятор {DeviceId} не смог подключиться к брокеру MQTT {Host}:{Port}: {Error}",
                DeviceId, _mqtt.Host, _mqtt.Port, ex.Message);
            return false;
        }
    }

    private async Task PublishAsync(
        IMqttClient client,
        MqttClientFactory factory,
        IReadOnlyList<SimulatedReading> readings,
        CancellationToken cancellationToken)
    {
        var timestamp = _timeProvider.GetUtcNow();
        try
        {
            foreach (var reading in readings)
            {
                var message = factory.CreateApplicationMessageBuilder()
                    .WithTopic(MqttTopics.Build(_mqtt.TopicPrefix, DeviceId, reading.AspectId, reading.ParameterId))
                    .WithPayload(new ReadingPayload(reading.Value, timestamp).ToJson())
                    .Build();
                await client.PublishAsync(message, cancellationToken);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Симулятор {DeviceId}: ошибка публикации: {Error}", DeviceId, ex.Message);
        }
    }
}
