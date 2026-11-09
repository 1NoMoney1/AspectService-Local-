namespace AspectService.Infrastructure.Mqtt;

/// <summary>Настройки подключения к брокеру MQTT (секция <c>Mqtt</c>).</summary>
public sealed class MqttOptions
{
    public const string Section = "Mqtt";

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 1883;

    /// <summary>
    /// Начало топиков по схеме <c>{TopicPrefix}/{deviceId}/{aspectId}/{parameterId}</c> (<see cref="MqttTopics"/>):
    /// в них публикуют данные симуляторы и шлюз сбора.
    /// </summary>
    public string TopicPrefix { get; set; } = "aspect/devices";

    /// <summary>
    /// Значения параметров, привязанных к точкам данных других протоколов (например, Modbus), приходят через
    /// шлюз сбора: он публикует их в топики <c>{TopicPrefix}/{twinId}/{aspectId}/{parameterId}</c>, а команды
    /// этим точкам принимает из тех же топиков с окончанием <c>/set</c>. Включается на узле двойников
    /// распределённой системы, где нет драйверов других протоколов.
    /// </summary>
    public bool ViaGateway { get; set; }

    /// <summary>Пауза между попытками подключения к брокеру.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Запустить встроенный брокер (MQTTnet) внутри сервиса. Удобно для разработки;
    /// при работе с внешним брокером (Mosquitto из docker-compose.yml) выключается.
    /// Встроенный брокер принимает подключения только с локального компьютера.
    /// </summary>
    public bool EmbeddedBroker { get; set; }
}
