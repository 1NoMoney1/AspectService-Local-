using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Шлюз сбора Modbus TCP → MQTT (edge): опрашивает устройства по карте регистров
/// (<see cref="ModbusDeviceAdapter"/>) и публикует значения в те же топики и в том же формате,
/// что и устройства с MQTT: <c>aspect/devices/{deviceId}/{aspectId}/{parameterId}</c>.
/// Поэтому дальше по системе Modbus не идёт: узлы двойников принимают данные только из MQTT.
/// </summary>
public sealed class ModbusMqttGateway : BackgroundService
{
    private readonly ModbusDeviceAdapter _adapter;
    private readonly MqttBus _bus;
    private readonly MqttOptions _mqtt;
    private readonly ILogger<ModbusMqttGateway> _logger;

    public ModbusMqttGateway(ModbusDeviceAdapter adapter, MqttBus bus, IOptions<MqttOptions> mqtt, ILogger<ModbusMqttGateway> logger)
    {
        _adapter = adapter;
        _bus = bus;
        _mqtt = mqtt.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Шлюз Modbus TCP → MQTT: публикация в {Prefix}", _mqtt.TopicPrefix);
        try
        {
            await foreach (var reading in _adapter.ReadAllAsync(stoppingToken))
            {
                var topic = MqttTopics.Build(_mqtt.TopicPrefix, reading.DeviceId, reading.AspectId, reading.ParameterId);
                _bus.Post(topic, new ReadingPayload(reading.Value, reading.Timestamp).ToJson());
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
