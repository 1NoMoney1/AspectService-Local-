using AspectService.Domain.Abstractions;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Mqtt;
using AspectService.Infrastructure.Persistence;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует хранилище двойников, хранилище истории SQLite, адаптеры MQTT и Modbus TCP,
    /// встроенный брокер MQTT и симуляторы двигателей.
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

        services.AddSingleton<ITwinRepository>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<TwinsOptions>>().Value;
            var directory = Path.Combine(AppContext.BaseDirectory, options.Directory);

            var repository = new InMemoryTwinRepository();
            foreach (var model in TwinDocumentLoader.LoadDirectory(directory))
                repository.Add(model);
            return repository;
        });

        // Файл базы создаётся при первом обращении, поэтому при History:Enabled=false его не будет.
        services.AddSingleton<IHistoryStore>(provider => new SqliteHistoryStore(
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
}
