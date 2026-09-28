using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AspectService.API.Tests;

/// <summary>
/// Экземпляр API со встроенным брокером MQTT на свободном порту, ускоренным симулятором
/// (показания каждые 50 мс), симулятором Modbus TCP на свободном порту и отдельной базой истории
/// во временном каталоге. У каждого теста
/// свой экземпляр, поэтому тесты не влияют друг на друга.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

    private readonly int _mqttPort = FreeTcpPort();
    private readonly int _modbusPort = FreeTcpPort();
    private readonly bool _ownsDatabase;
    private readonly IReadOnlyDictionary<string, string?> _settings;

    /// <param name="databasePath">Файл базы истории; если не задан, создаётся временный и удаляется вместе с экземпляром.</param>
    /// <param name="settings">Дополнительные настройки поверх настроек по умолчанию для тестов.</param>
    public ApiFactory(string? databasePath = null, IReadOnlyDictionary<string, string?>? settings = null)
    {
        _ownsDatabase = databasePath is null;
        DatabasePath = databasePath ?? NewDatabasePath();
        _settings = settings ?? new Dictionary<string, string?>();
    }

    public string DatabasePath { get; }

    public static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "aspect-api-tests", Guid.NewGuid().ToString("N"), "history.db");

    public static void DeleteDatabase(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath)!;
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_ownsDatabase)
            DeleteDatabase(DatabasePath);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Mqtt:Host"] = "127.0.0.1",
            ["Mqtt:Port"] = _mqttPort.ToString(),
            ["Mqtt:EmbeddedBroker"] = "true",
            ["Mqtt:ReconnectDelay"] = "00:00:00.100",
            ["Simulator:Interval"] = "00:00:00.050",
            ["Simulator:Seed"] = "1",
            ["ModbusSimulator:Port"] = _modbusPort.ToString(),
            ["ModbusSimulator:Interval"] = "00:00:00.050",
            ["ModbusSimulator:Seed"] = "2",
            ["Modbus:Devices:0:Port"] = _modbusPort.ToString(),
            ["Modbus:Devices:0:PollInterval"] = "00:00:00.050",
            ["Modbus:Devices:0:ReconnectDelay"] = "00:00:00.100",
            ["History:DatabasePath"] = DatabasePath,
            ["History:FlushInterval"] = "00:00:00.200",
        };
        foreach (var (key, value) in _settings)
            settings[key] = value;

        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
        builder.ConfigureLogging(logging => logging.ClearProviders());
    }

    public async Task<T> GetAsync<T>(string url)
    {
        var response = await CreateClient().GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    public Task<HttpResponseMessage> PutAsync(string url, object body) =>
        CreateClient().PutAsJsonAsync(url, body, Json);

    /// <summary>Повторяет запрос, пока ответ не удовлетворит условию.</summary>
    public async Task<T> WaitForAsync<T>(string url, Func<T, bool> condition, string description)
    {
        using var timeout = new CancellationTokenSource(WaitTimeout);
        while (true)
        {
            var value = await GetAsync<T>(url);
            if (condition(value))
                return value;
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Не дождались: {description}");
            await Task.Delay(100);
        }
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
