namespace AspectService.Infrastructure.Mqtt;

/// <summary>Настройки подключения к брокеру MQTT (секция <c>Mqtt</c>).</summary>
public sealed class MqttOptions
{
    public const string Section = "Mqtt";

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 1883;

    /// <summary>Начало топика: <c>{TopicPrefix}/{deviceId}/{aspectId}/{parameterId}</c>.</summary>
    public string TopicPrefix { get; set; } = "aspect/devices";

    /// <summary>
    /// Устройства, измерения которых принимает адаптер MQTT; пустой список - все устройства.
    /// Узел двойников распределённой системы подписывается только на свои устройства.
    /// </summary>
    public List<string> Devices { get; set; } = [];

    /// <summary>Пауза между попытками подключения к брокеру.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Запустить встроенный брокер (MQTTnet) внутри сервиса. Удобно для разработки;
    /// при работе с внешним брокером (Mosquitto из docker-compose.yml) выключается.
    /// Встроенный брокер принимает подключения только с локального компьютера.
    /// </summary>
    public bool EmbeddedBroker { get; set; }
}
