using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Persistence;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure;

/// <summary>
/// Регистрация инфраструктуры. <see cref="AddAspectInfrastructure"/> собирает монолит; остальные методы -
/// отдельные части, из которых собираются процессы распределённого режима (см. <see cref="NodeRole"/>).
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Монолит: хранилище двойников, хранилища истории и настроек в JSON-файлах,
    /// адаптеры MQTT и Modbus TCP, встроенный брокер MQTT и симуляторы двигателей.
    /// </summary>
    public static IServiceCollection AddAspectInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAspectOptions(configuration);
        services.AddTwinModels();
        services.AddLocalHistoryStore();
        services.AddMqttDeviceAdapter();
        services.AddModbusDeviceAdapter();

        // Брокер регистрируется первым, чтобы запуститься раньше симулятора.
        services.AddEmbeddedMqttBroker();
        services.AddPumpSimulators();

        return services;
    }

    /// <summary>Настройки всех секций и источник времени.</summary>
    public static IServiceCollection AddAspectOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<NodeOptions>(configuration.GetSection(NodeOptions.Section));
        services.Configure<MqttOptions>(configuration.GetSection(MqttOptions.Section));
        services.Configure<SimulatorOptions>(configuration.GetSection(SimulatorOptions.Section));
        services.Configure<TwinsOptions>(configuration.GetSection(TwinsOptions.Section));
        services.Configure<HistoryOptions>(configuration.GetSection(HistoryOptions.Section));
        services.Configure<ModbusOptions>(configuration.GetSection(ModbusOptions.Section));
        services.Configure<ModbusSimulatorOptions>(configuration.GetSection(ModbusSimulatorOptions.Section));
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>
    /// Двойники процесса и хранилище изменённых настроек. Монолит загружает все описания; узел двойников
    /// (<see cref="NodeRole.Twins"/>) - свои двойники и реплики их подсистем, которые ведут другие узлы
    /// (<see cref="TwinOwnership"/>). Сохранённые настройки применяются только к своим двойникам:
    /// настройки реплик приходят от их узлов.
    /// </summary>
    public static IServiceCollection AddTwinModels(this IServiceCollection services)
    {
        services.AddSingleton<ITwinSettingsStore>(provider => new JsonTwinSettingsStore(
            provider.GetRequiredService<IOptions<TwinsOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));

        services.AddSingleton(provider =>
        {
            var node = provider.GetRequiredService<IOptions<NodeOptions>>().Value;
            return node.Role == NodeRole.Twins ? new TwinOwnership(node.Twins) : TwinOwnership.All;
        });

        services.AddSingleton<ITwinRepository>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<TwinsOptions>>().Value;
            var directory = Path.Combine(AppContext.BaseDirectory, options.Directory);
            var ownership = provider.GetRequiredService<TwinOwnership>();
            var settings = provider.GetRequiredService<ITwinSettingsStore>();
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(JsonTwinSettingsStore));

            var repository = new InMemoryTwinRepository();
            foreach (var model in TwinDocumentLoader.LoadDirectory(directory, ownership.Owned))
            {
                if (ownership.Owns(model.Id))
                    ApplySavedSettings(model, settings, logger);
                repository.Add(model);
            }

            return repository;
        });

        return services;
    }

    /// <summary>История параметров в файлах JSON Lines этого процесса.</summary>
    public static IServiceCollection AddLocalHistoryStore(this IServiceCollection services)
    {
        // Каталоги создаются при первой записи, поэтому при History:Enabled=false их не будет.
        services.AddSingleton<IHistoryStore>(provider => new JsonHistoryStore(
            provider.GetRequiredService<IOptions<HistoryOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));
        return services;
    }

    public static IServiceCollection AddMqttDeviceAdapter(this IServiceCollection services)
    {
        services.AddSingleton<IDeviceAdapter, MqttDeviceAdapter>();
        return services;
    }

    public static IServiceCollection AddModbusDeviceAdapter(this IServiceCollection services)
    {
        services.TryAddSingleton<ModbusDeviceAdapter>();
        services.AddSingleton<IDeviceAdapter>(provider => provider.GetRequiredService<ModbusDeviceAdapter>());
        return services;
    }

    /// <summary>Встроенный брокер MQTT; запускается, только если включён <see cref="MqttOptions.EmbeddedBroker"/>.</summary>
    public static IServiceCollection AddEmbeddedMqttBroker(this IServiceCollection services)
    {
        services.AddHostedService<EmbeddedMqttBroker>();
        return services;
    }

    /// <summary>Симуляторы двигателей: <c>pump-01</c> с MQTT и <c>pump-02</c> с сервером Modbus TCP.</summary>
    public static IServiceCollection AddPumpSimulators(this IServiceCollection services)
    {
        services.AddSingleton<PumpMotorSimulator>();
        services.AddHostedService(provider => provider.GetRequiredService<PumpMotorSimulator>());
        services.AddSingleton<ISimulatedDevice>(provider => provider.GetRequiredService<PumpMotorSimulator>());
        services.AddSingleton<ModbusPumpSimulator>();
        services.AddHostedService(provider => provider.GetRequiredService<ModbusPumpSimulator>());
        services.AddSingleton<ISimulatedDevice>(provider => provider.GetRequiredService<ModbusPumpSimulator>());
        return services;
    }

    /// <summary>
    /// Подключение узла распределённой системы к брокеру (<see cref="MqttBus"/>). При обрыве связи брокер
    /// публикует, что узел недоступен (LWT); архив истории подключается с постоянной сессией.
    /// </summary>
    public static IServiceCollection AddMqttBus(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var node = provider.GetRequiredService<IOptions<NodeOptions>>().Value;
            var offline = new NodeAnnouncement(node.NodeId, node.Role, Online: false, node.Url, [], []);
            return new MqttBusSettings(
                ClientId: $"aspect-{node.NodeId}",
                PersistentSession: node.Role == NodeRole.History,
                WillTopic: BusTopics.Node(node.TopicRoot, node.NodeId),
                WillPayload: BusJson.Serialize(offline));
        });
        services.AddSingleton<MqttBus>();
        services.AddHostedService(provider => provider.GetRequiredService<MqttBus>());
        return services;
    }

    /// <summary>Шлюз сбора: опрос устройств Modbus TCP и публикация значений в MQTT.</summary>
    public static IServiceCollection AddModbusMqttGateway(this IServiceCollection services)
    {
        services.TryAddSingleton<ModbusDeviceAdapter>();
        services.AddHostedService<ModbusMqttGateway>();
        return services;
    }

    /// <summary>Архив истории: приём зафиксированных значений из MQTT и запись в JSON Lines.</summary>
    public static IServiceCollection AddHistoryArchive(this IServiceCollection services)
    {
        services.AddSingleton(provider => new JsonHistoryStore(
            provider.GetRequiredService<IOptions<HistoryOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));
        services.AddHostedService<HistoryArchiveService>();
        return services;
    }

    /// <summary>
    /// Применяет к модели настройки, изменённые через API в прошлых запусках. Настройка, которая
    /// больше не подходит к описанию (параметр удалён, ve вне новой области определения), пропускается.
    /// </summary>
    private static void ApplySavedSettings(ComplexModel model, ITwinSettingsStore store, ILogger logger)
    {
        foreach (var (parameterId, settings) in store.Load(model.Id))
        {
            try
            {
                model.ApplySettings(parameterId, settings);
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
            {
                logger.LogWarning("Сохранённая настройка параметра «{Parameter}» двойника «{Twin}» не применена: {Reason}",
                    parameterId, model.Id, ex.Message.Split('\n')[0]);
            }
        }
    }
}
