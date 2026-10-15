namespace AspectService.Infrastructure.Distributed;

/// <summary>
/// Роль процесса. Монолит запускает всё в одном процессе; в распределённом режиме каждая
/// часть работает отдельным процессом (контейнером), а связь между ними идёт только через
/// брокер MQTT и REST API узлов.
/// </summary>
public enum NodeRole
{
    /// <summary>Всё в одном процессе: брокер, симуляторы, адаптеры MQTT и Modbus TCP, все двойники, история и REST API.</summary>
    Monolith,

    /// <summary>Брокер MQTT (MQTTnet) для запуска распределённого режима без Docker.</summary>
    Broker,

    /// <summary>Устройства: симуляторы двигателей (MQTT и/или Modbus TCP) и приём команд внедрения неисправностей.</summary>
    Devices,

    /// <summary>Шлюз сбора: опрашивает устройства по Modbus TCP и публикует их значения в MQTT.</summary>
    ModbusGateway,

    /// <summary>Узел двойников: ведёт свои двойники (<see cref="NodeOptions.Twins"/>), публикует их состояние и отдаёт их REST API.</summary>
    Twins,

    /// <summary>Архив истории: записывает зафиксированные значения всех двойников в JSON Lines и отдаёт их узлам.</summary>
    History,

    /// <summary>API-шлюз: единый REST API и Swagger; запросы передаются узлам, которые ведут двойники.</summary>
    Gateway,
}

/// <summary>Роль процесса и его место в распределённой системе (секция <c>Node</c>).</summary>
public sealed class NodeOptions
{
    public const string Section = "Node";

    public NodeRole Role { get; set; } = NodeRole.Monolith;

    /// <summary>Уникальный идентификатор узла; по умолчанию - роль и имя компьютера (<see cref="NodeId"/>).</summary>
    public string? Id { get; set; }

    /// <summary>Двойники, которые ведёт узел с ролью <see cref="NodeRole.Twins"/>.</summary>
    public List<string> Twins { get; set; } = [];

    /// <summary>Адрес REST API узла двойников, по которому к нему обращается API-шлюз.</summary>
    public string? Url { get; set; }

    /// <summary>Адрес архива истории (роль <see cref="NodeRole.History"/>), из которого узлы двойников читают историю.</summary>
    public string HistoryUrl { get; set; } = "http://localhost:5310";

    /// <summary>Начало служебных топиков (<see cref="BusTopics"/>).</summary>
    public string TopicRoot { get; set; } = "aspect";

    /// <summary>
    /// Как часто узел повторяет объявление и состояние своих двойников (retained). Повтор восстанавливает
    /// состояние у подписчика, который пропустил сообщение, и на брокере, перезапущенном без сохранения.
    /// </summary>
    public TimeSpan AnnounceInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Идентификатор узла: <see cref="Id"/> или, если он не задан, роль и имя компьютера.</summary>
    public string NodeId => string.IsNullOrWhiteSpace(Id) ? $"{Role}-{Environment.MachineName}".ToLowerInvariant() : Id;
}
