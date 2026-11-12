using AspectService.Domain.Abstractions;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Sources;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Шлюз сбора Modbus TCP ↔ MQTT (edge). Таблицу привязок (<see cref="SourceRegistry"/>) получает от узлов
/// двойников через брокер (<c>{root}/twins/+/sources/+</c>, retained), опрашивает по ней устройства
/// (<see cref="ModbusDeviceAdapter"/>) и публикует значения в топики по схеме <see cref="MqttTopics"/>:
/// <c>aspect/devices/{twinId}/{aspectId}/{parameterId}</c>. Команды точкам Modbus принимает из тех же топиков
/// с окончанием <c>/set</c> и записывает в регистры. Поэтому дальше по системе Modbus не идёт:
/// узлы двойников обмениваются данными с устройствами только через MQTT.
/// </summary>
public sealed class ModbusMqttGateway : BackgroundService
{
    private readonly ModbusDeviceAdapter _adapter;
    private readonly SourceRegistry _sources;
    private readonly MqttBus _bus;
    private readonly MqttOptions _mqtt;
    private readonly string _root;
    private readonly ILogger<ModbusMqttGateway> _logger;

    public ModbusMqttGateway(
        ModbusDeviceAdapter adapter,
        SourceRegistry sources,
        MqttBus bus,
        IOptions<MqttOptions> mqtt,
        IOptions<NodeOptions> node,
        ILogger<ModbusMqttGateway> logger)
    {
        _adapter = adapter;
        _sources = sources;
        _bus = bus;
        _mqtt = mqtt.Value;
        _root = node.Value.TopicRoot;
        _logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _bus.Subscribe(BusTopics.AllTwinParameters(_root, BusTopics.Sources), OnSource, MqttQualityOfServiceLevel.AtLeastOnce);
        _bus.Subscribe(MqttTopics.CommandFilter(_mqtt.TopicPrefix), OnCommand, MqttQualityOfServiceLevel.AtLeastOnce);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Шлюз Modbus TCP ↔ MQTT: публикация в {Prefix}", _mqtt.TopicPrefix);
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

    private void OnSource(string topic, System.Buffers.ReadOnlySequence<byte> payload)
    {
        if (!BusTopics.TryParseTwinParameter(_root, topic, out var twinId, out _, out var parameterId))
            return;

        if (!BusJson.TryDeserialize<SourceMessage>(payload, out var message))
        {
            _logger.LogWarning("Некорректная привязка в топике {Topic}, пропущена", topic);
            return;
        }

        if (message.Source is null)
        {
            _sources.Remove(twinId, parameterId);
            return;
        }

        try
        {
            _sources.Set(new SourceBinding(twinId, message.AspectId, parameterId, message.Source.ToSource()));
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning("Некорректная привязка в топике {Topic}: {Error}", topic, ex.Message);
        }
    }

    private void OnCommand(string topic, System.Buffers.ReadOnlySequence<byte> payload)
    {
        if (!MqttTopics.TryParseCommand(_mqtt.TopicPrefix, topic, out var twinId, out _, out var parameterId)
            || !_sources.TryFind(twinId, parameterId, out var binding)
            || !_adapter.Serves(binding.Source))
            return;

        if (!binding.Source.Writable)
        {
            _logger.LogWarning("Команда в топике {Topic} пропущена: точка данных {Source} только для чтения", topic, binding.Source);
            return;
        }

        if (!ReadingPayload.TryParse(payload, out var value, out _))
        {
            _logger.LogWarning("Некорректная команда в топике {Topic}, пропущена", topic);
            return;
        }

        _ = WriteAsync(new DeviceCommand(binding.TwinId, binding.AspectId, binding.ParameterId, binding.Source, value));
    }

    private async Task WriteAsync(DeviceCommand command)
    {
        try
        {
            await _adapter.WriteAsync(command, CancellationToken.None);
            _logger.LogInformation("Команда {TwinId}/{ParameterId} = {Value} записана по Modbus TCP ({Source})",
                command.TwinId, command.ParameterId, command.Value, command.Source);
        }
        catch (DeviceCommandException ex)
        {
            _logger.LogWarning("Команда {TwinId}/{ParameterId} не выполнена: {Error}", command.TwinId, command.ParameterId, ex.Message);
        }
    }
}
