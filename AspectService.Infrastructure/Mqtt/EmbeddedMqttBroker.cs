using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet.Server;

namespace AspectService.Infrastructure.Mqtt;

/// <summary>
/// Встроенный брокер MQTT. Запускается, только если включён <see cref="MqttOptions.EmbeddedBroker"/>,
/// и принимает подключения только с локального компьютера.
/// </summary>
public sealed class EmbeddedMqttBroker : IHostedService, IDisposable
{
    private readonly MqttOptions _options;
    private readonly ILogger<EmbeddedMqttBroker> _logger;
    private MqttServer? _server;

    public EmbeddedMqttBroker(IOptions<MqttOptions> options, ILogger<EmbeddedMqttBroker> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.EmbeddedBroker)
            return;

        // Без поддержки IPv6 (например, в некоторых контейнерах) слушатель ::1 не создаётся:
        // IPAddress.None отключает его в MQTTnet.
        var factory = new MqttServerFactory();
        var serverOptions = factory.CreateServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
            .WithDefaultEndpointBoundIPV6Address(Socket.OSSupportsIPv6 ? IPAddress.IPv6Loopback : IPAddress.None)
            .WithDefaultEndpointPort(_options.Port)
            // Архив истории распределённой системы подключается с постоянной сессией.
            .WithPersistentSessions(true)
            .Build();

        _server = factory.CreateMqttServer(serverOptions);
        await _server.StartAsync();
        _logger.LogInformation("Встроенный брокер MQTT запущен на порту {Port}", _options.Port);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Хост может вызвать остановку повторно, а одновременная остановка сервера MQTTnet
        // приводит к ошибке внутри библиотеки: сервер останавливается один раз.
        if (Interlocked.Exchange(ref _server, null) is not { } server)
            return;

        await server.StopAsync(new MqttServerStopOptions());
        server.Dispose();
        _logger.LogInformation("Встроенный брокер MQTT остановлен");
    }

    public void Dispose() => Interlocked.Exchange(ref _server, null)?.Dispose();
}
