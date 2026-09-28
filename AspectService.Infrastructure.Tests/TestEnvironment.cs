using System.Net;
using System.Net.Sockets;

namespace AspectService.Infrastructure.Tests;

internal static class TestEnvironment
{
    /// <summary>Каталог с описаниями двойников из AspectService.API/Twins, скопированными в выходной каталог тестов.</summary>
    public static string TwinsDirectory => Path.Combine(AppContext.BaseDirectory, "Twins");

    public static string PumpMotorFile => Path.Combine(TwinsDirectory, "pump-01.json");

    public static readonly DateTimeOffset T0 = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Свободный TCP-порт для брокера MQTT, чтобы тесты не зависели от порта 1883.</summary>
    public static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
