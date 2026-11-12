using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AspectService.API.Tests;

/// <summary>
/// Распределённая система в одном тестовом процессе: каждый узел - отдельный экземпляр сервиса со своей
/// ролью, как контейнер в docker-compose. Узлы связаны только через встроенный брокер MQTT на свободном порту
/// и HTTP; запросы HTTP между узлами (шлюз → узел двойников, узел двойников → архив истории) направляются
/// в тестовый сервер узла по имени хоста, например <c>http://twin-pump-01</c>.
/// </summary>
public sealed class Cluster : IAsyncDisposable
{
    public const string Gateway = "gateway";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, ClusterNode> _nodes = new();
    private readonly int _mqttPort = FreeTcpPort();
    private readonly int _modbusPort = FreeTcpPort();

    private readonly IReadOnlyDictionary<string, string?> _settings;

    private Cluster(IReadOnlyDictionary<string, string?>? settings)
    {
        _settings = settings ?? new Dictionary<string, string?>();
    }

    /// <summary>Каталог данных: архив истории в <c>history</c>, настройки узлов в <c>settings-{узел}</c>.</summary>
    public string DataDirectory { get; } = ApiFactory.NewDataDirectory();

    public string HistoryDirectory => Path.Combine(DataDirectory, "history");

    /// <summary>Запускает брокер, устройства, шлюз Modbus, архив истории, три узла двойников и API-шлюз.</summary>
    /// <remarks>
    /// Тестовые сборки работают параллельно, и выбранный порт может занять другой процесс:
    /// тогда кластер запускается заново на других портах.
    /// </remarks>
    /// <param name="settings">Дополнительные настройки всех узлов.</param>
    public static Cluster Start(IReadOnlyDictionary<string, string?>? settings = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            var cluster = new Cluster(settings);
            try
            {
                return cluster.StartNodes();
            }
            catch (Exception ex) when (attempt < 3 && IsPortConflict(ex))
            {
                cluster.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }

    private static bool IsPortConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
                return true;
        }

        return false;
    }

    private Cluster StartNodes()
    {
        var cluster = this;
        cluster.Start("broker", new() { ["Node:Role"] = "Broker" });
        cluster.Start("history", new()
        {
            ["Node:Role"] = "History",
            ["History:Directory"] = cluster.HistoryDirectory,
            ["History:FlushInterval"] = "00:00:00.200",
        });
        cluster.Start("devices", new()
        {
            ["Node:Role"] = "Devices",
            ["Simulator:Interval"] = "00:00:00.050",
            ["Simulator:Seed"] = "1",
            ["ModbusSimulator:Port"] = cluster._modbusPort.ToString(),
            ["ModbusSimulator:Interval"] = "00:00:00.050",
            ["ModbusSimulator:Seed"] = "2",
        });
        cluster.Start("modbus-gateway", new()
        {
            ["Node:Role"] = "ModbusGateway",
            ["Modbus:Devices:0:Port"] = cluster._modbusPort.ToString(),
            ["Modbus:Devices:0:PollInterval"] = "00:00:00.050",
            ["Modbus:Devices:0:ReconnectDelay"] = "00:00:00.100",
        });
        foreach (var twin in new[] { "pump-01", "pump-02", "station-01" })
            cluster.StartTwinNode(twin);
        cluster.Start(Gateway, new() { ["Node:Role"] = "Gateway" });
        return cluster;
    }

    /// <summary>Клиент API-шлюза - единой точки входа, как в docker-compose.</summary>
    public HttpClient Client(string node = Gateway) => _nodes[node].CreateClient();

    /// <summary>Останавливает узел, как при остановке его контейнера.</summary>
    public async Task StopAsync(string node)
    {
        if (_nodes.TryRemove(node, out var instance))
            await instance.DisposeAsync();
    }

    public async Task<T> GetAsync<T>(string url)
    {
        var response = await Client().GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }

    public Task<HttpResponseMessage> PutAsync(string url, object body) => Client().PutAsJsonAsync(url, body, ApiFactory.Json);

    /// <summary>Повторяет запрос к шлюзу, пока ответ не удовлетворит условию; ответы с ошибкой тоже повторяются.</summary>
    public async Task<T> WaitForAsync<T>(string url, Func<T, bool> condition, string description)
    {
        using var timeout = new CancellationTokenSource(WaitTimeout);
        while (true)
        {
            var response = await Client().GetAsync(url);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json) is { } value && condition(value))
                return value;
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Не дождались: {description} (последний ответ {(int)response.StatusCode})");
            await Task.Delay(100);
        }
    }

    /// <summary>Ждёт, пока запрос к шлюзу не вернёт заданный код.</summary>
    public async Task<HttpResponseMessage> WaitForStatusAsync(string url, HttpStatusCode status, string description)
    {
        using var timeout = new CancellationTokenSource(WaitTimeout);
        while (true)
        {
            var response = await Client().GetAsync(url);
            if (response.StatusCode == status)
                return response;
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Не дождались: {description} (последний ответ {(int)response.StatusCode})");
            await Task.Delay(100);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // API-шлюз и узлы двойников останавливаются раньше брокера, как при docker compose down.
        foreach (var node in _nodes.Keys.OrderBy(n => n == "broker").ToList())
            await StopAsync(node);
        ApiFactory.DeleteDataDirectory(DataDirectory);
    }

    private void StartTwinNode(string twinId) =>
        Start($"twin-{twinId}", new()
        {
            ["Node:Role"] = "Twins",
            ["Node:Twins:0"] = twinId,
            ["Node:Url"] = $"http://twin-{twinId}",
            ["Node:HistoryUrl"] = "http://history",
            ["Twins:SettingsDirectory"] = Path.Combine(DataDirectory, $"settings-twin-{twinId}"),
            ["History:FlushInterval"] = "00:00:00.200",
        });

    private void Start(string name, Dictionary<string, string?> settings)
    {
        settings["Node:Id"] = name;
        settings["Mqtt:Host"] = "127.0.0.1";
        settings["Mqtt:Port"] = _mqttPort.ToString();
        settings["Mqtt:ReconnectDelay"] = "00:00:00.100";
        settings["Node:AnnounceInterval"] = "00:00:01";
        foreach (var (key, value) in _settings)
            settings[key] = value;

        var node = new ClusterNode(settings, () => new ClusterHandler(this));
        _nodes[name] = node;
        _ = node.Server; // запуск узла
    }

    private HttpMessageHandler? Resolve(string host) => _nodes.TryGetValue(host, out var node) ? node.Server.CreateHandler() : null;

    /// <summary>
    /// Свободный порт вне эфемерного диапазона ОС: так кластер не конкурирует за порты с тестами,
    /// которые получают свободный порт у системы.
    /// </summary>
    private static int FreeTcpPort()
    {
        while (true)
        {
            var port = Random.Shared.Next(20_000, 30_000);
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
            }
        }
    }

    /// <summary>Узел системы - экземпляр сервиса с заданной ролью.</summary>
    private sealed class ClusterNode(IReadOnlyDictionary<string, string?> settings, Func<HttpMessageHandler> handler) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Роль узла читается при сборке процесса, поэтому настройки передаются как настройки хоста:
            // они доступны программе сразу, а не после builder.Build().
            builder.UseEnvironment("Development");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
                services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(handler)));
        }
    }

    /// <summary>Передаёт запрос тестовому серверу узла с именем хоста из адреса; остановленный узел недоступен.</summary>
    private sealed class ClusterHandler(Cluster cluster) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var target = cluster.Resolve(request.RequestUri!.Host)
                ?? throw new HttpRequestException($"Узел {request.RequestUri.Host} недоступен.");
            return new HttpMessageInvoker(target, disposeHandler: true).SendAsync(request, cancellationToken);
        }
    }
}
