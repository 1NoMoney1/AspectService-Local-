using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Infrastructure.Configuration;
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

public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует хранилище двойников, хранилища истории и настроек в JSON-файлах,
    /// адаптеры MQTT и Modbus TCP, встроенный брокер MQTT и симуляторы двигателей.
    /// </summary>
    public static IServiceCollection AddAspectInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MqttOptions>(configuration.GetSection(MqttOptions.Section));
        services.Configure<SimulatorOptions>(configuration.GetSection(SimulatorOptions.Section));
        services.Configure<TwinsOptions>(configuration.GetSection(TwinsOptions.Section));
        services.Configure<HistoryOptions>(configuration.GetSection(HistoryOptions.Section));
        services.Configure<ModbusOptions>(configuration.GetSection(ModbusOptions.Section));
        services.Configure<ModbusSimulatorOptions>(configuration.GetSection(ModbusSimulatorOptions.Section));
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<ITwinSettingsStore>(provider => new JsonTwinSettingsStore(
            provider.GetRequiredService<IOptions<TwinsOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));

        services.AddSingleton<ITwinRepository>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<TwinsOptions>>().Value;
            var directory = Path.Combine(AppContext.BaseDirectory, options.Directory);
            var settings = provider.GetRequiredService<ITwinSettingsStore>();
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(JsonTwinSettingsStore));

            var repository = new InMemoryTwinRepository();
            foreach (var model in TwinDocumentLoader.LoadDirectory(directory))
            {
                ApplySavedSettings(model, settings, logger);
                repository.Add(model);
            }

            return repository;
        });

        // Каталоги создаются при первой записи, поэтому при History:Enabled=false их не будет.
        services.AddSingleton<IHistoryStore>(provider => new JsonHistoryStore(
            provider.GetRequiredService<IOptions<HistoryOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));

        services.AddSingleton<IDeviceAdapter, MqttDeviceAdapter>();
        services.AddSingleton<IDeviceAdapter, ModbusDeviceAdapter>();

        // Брокер регистрируется первым, чтобы запуститься раньше симулятора.
        services.AddHostedService<EmbeddedMqttBroker>();
        services.AddSingleton<PumpMotorSimulator>();
        services.AddHostedService(provider => provider.GetRequiredService<PumpMotorSimulator>());
        services.AddSingleton<ISimulatedDevice>(provider => provider.GetRequiredService<PumpMotorSimulator>());
        services.AddSingleton<ModbusPumpSimulator>();
        services.AddHostedService(provider => provider.GetRequiredService<ModbusPumpSimulator>());
        services.AddSingleton<ISimulatedDevice>(provider => provider.GetRequiredService<ModbusPumpSimulator>());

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
