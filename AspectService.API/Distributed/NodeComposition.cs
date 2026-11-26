using AspectService.API.Services;
using AspectService.Domain.Abstractions;
using AspectService.Infrastructure;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace AspectService.API.Distributed;

/// <summary>
/// Состав процесса по роли (<c>Node:Role</c>). Монолит собирает всё в одном процессе, как на шагах 1-7;
/// в распределённом режиме процесс выполняет одну роль, а с другими процессами связан только через
/// брокер MQTT и REST API. Код ролей общий: монолит - это те же части в одном процессе.
/// </summary>
public static class NodeComposition
{
    private const string HistoryClientName = "history";

    /// <summary>Регистрирует службы роли, заданной в конфигурации.</summary>
    /// <returns>Роль процесса.</returns>
    public static NodeRole AddNodeRole(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var node = configuration.GetSection(NodeOptions.Section).Get<NodeOptions>() ?? new NodeOptions();

        if (node.Role == NodeRole.Monolith)
        {
            // Хранилище двойников, история и настройки в JSON-файлах, адаптеры MQTT и Modbus TCP,
            // встроенный брокер и симуляторы двигателей.
            services.AddAspectInfrastructure(configuration);
            AddLocalTwins(services);
            return node.Role;
        }

        services.AddAspectOptions(configuration);

        // Шина регистрируется первой: она запускается раньше остальных служб и останавливается последней,
        // после того как узел записал последние значения истории.
        services.AddMqttBus();
        services.AddSingleton<NodeAnnouncer>();
        services.AddHostedService(provider => provider.GetRequiredService<NodeAnnouncer>());

        switch (node.Role)
        {
            case NodeRole.Broker:
                services.PostConfigure<MqttOptions>(options => options.EmbeddedBroker = true);
                services.AddEmbeddedMqttBroker();
                break;

            case NodeRole.Devices:
                services.AddPumpSimulators();
                services.AddHostedService<SimulatorControlService>();
                break;

            case NodeRole.ModbusGateway:
                services.AddModbusMqttGateway();
                break;

            case NodeRole.History:
                services.AddHistoryArchive();
                break;

            case NodeRole.Twins:
                AddTwinNode(services, node);
                break;

            case NodeRole.Gateway:
                services.AddSingleton<NodeDirectory>();
                services.AddHostedService(provider => provider.GetRequiredService<NodeDirectory>());
                services.AddSingleton<INodeRegistry>(provider => provider.GetRequiredService<NodeDirectory>());
                services.AddHttpClient(RemoteTwinService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
                services.AddSingleton<ITwinService, RemoteTwinService>();
                services.AddSingleton<ISimulatorRegistry, RemoteSimulatorRegistry>();
                break;
        }

        return node.Role;
    }

    /// <summary>Есть ли у роли REST API двойников.</summary>
    public static bool HasTwinApi(this NodeRole role) => role is NodeRole.Monolith or NodeRole.Twins or NodeRole.Gateway;

    /// <summary>Эндпоинты роли: REST API двойников, внутренний API архива истории и проверка работоспособности.</summary>
    public static void MapNodeRole(this WebApplication app, NodeRole role)
    {
        var node = app.Services.GetRequiredService<IOptions<NodeOptions>>().Value;
        app.MapGet("/health", () => Results.Ok(new { node = node.NodeId, role = node.Role.ToString() }))
            .ExcludeFromDescription();

        if (role is NodeRole.Monolith or NodeRole.ModbusGateway)
            app.MapModbusPoint();
        if (role.HasTwinApi())
            app.MapControllers();
        if (role == NodeRole.History)
            app.MapHistoryArchive();
    }

    /// <summary>Двойники этого процесса: сервис доступа, сохранение истории и приём измерений.</summary>
    private static void AddLocalTwins(IServiceCollection services)
    {
        services.AddSingleton<TwinService>();
        services.AddSingleton<ITwinService>(provider => provider.GetRequiredService<TwinService>());
        services.AddSingleton<ISimulatorRegistry, LocalSimulatorRegistry>();
        services.AddSingleton<INodeRegistry, LocalNodeRegistry>();

        // Порядок важен: история восстанавливается до начала приёма измерений.
        services.AddHostedService<TwinHistoryService>();
        services.AddHostedService<TwinIngestionService>();
    }

    /// <summary>
    /// Узел двойников: свои двойники и реплики подсистем, обмен с устройствами только через MQTT (точки данных
    /// других протоколов - через шлюз сбора), история через архив, публикация результатов и поддержка реплик.
    /// </summary>
    private static void AddTwinNode(IServiceCollection services, NodeOptions node)
    {
        if (node.Twins.Count == 0)
            throw new InvalidOperationException("Узлу с ролью Twins не заданы двойники (Node:Twins).");
        if (string.IsNullOrWhiteSpace(node.Url))
            throw new InvalidOperationException("Узлу с ролью Twins не задан адрес REST API (Node:Url), по которому к нему обращается API-шлюз.");

        // Таблица привязок узла - только его двойники, поэтому и подписки адаптера MQTT только на их точки данных.
        // Драйверов других протоколов на узле нет: значения точек Modbus приходят от шлюза сбора.
        services.PostConfigure<MqttOptions>(options => options.ViaGateway = true);

        services.AddTwinModels();
        services.AddMqttDeviceAdapter();
        services.AddHttpClient(HistoryClientName, client => client.BaseAddress = new Uri(node.HistoryUrl.TrimEnd('/') + "/"));
        services.AddSingleton<IHistoryStore>(provider => new RemoteHistoryStore(
            provider.GetRequiredService<MqttBus>(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(HistoryClientName),
            node.TopicRoot));

        AddLocalTwins(services);
        services.AddHostedService<TwinReplicator>();
        services.AddHostedService<TwinPublisher>();
    }

    /// <summary>Внутренний API архива истории: из него узлы двойников читают историю старше окна в памяти.</summary>
    private static void MapHistoryArchive(this WebApplication app)
    {
        var history = app.MapGroup("/internal/history/{twinId}/{parameterId}").ExcludeFromDescription();

        history.MapGet("", (string twinId, string parameterId, DateTimeOffset? from, DateTimeOffset? to, JsonHistoryStore store, CancellationToken cancellationToken) =>
            store.GetAsync(twinId, parameterId, from, to, cancellationToken));

        history.MapGet("/neighbors", async (string twinId, string parameterId, DateTimeOffset at, JsonHistoryStore store, CancellationToken cancellationToken) =>
        {
            var (before, after) = await store.GetNeighborsAsync(twinId, parameterId, at, cancellationToken);
            return new HistoryNeighbors(before, after);
        });
    }
}
