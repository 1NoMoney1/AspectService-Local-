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
/// Экземпляр API со встроенным брокером MQTT на свободном порту и ускоренным симулятором
/// (показания каждые 50 мс). У каждого теста свой экземпляр, поэтому тесты не влияют друг на друга.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

    private readonly int _mqttPort = FreeTcpPort();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mqtt:Host"] = "127.0.0.1",
            ["Mqtt:Port"] = _mqttPort.ToString(),
            ["Mqtt:EmbeddedBroker"] = "true",
            ["Mqtt:ReconnectDelay"] = "00:00:00.100",
            ["Simulator:Interval"] = "00:00:00.050",
            ["Simulator:Seed"] = "1",
        }));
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
