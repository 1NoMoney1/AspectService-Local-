using System.Net;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Simulation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

public class ModbusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(380.25f)]
    [InlineData(-40f)]
    [InlineData(0f)]
    [InlineData(1460.5f)]
    public void Float_RoundTripsThroughTwoRegisters(float value)
    {
        var (high, low) = ModbusProtocol.ToRegisters(value);

        Assert.Equal(value, ModbusProtocol.FromRegisters(high, low));
    }

    [Fact]
    public void Float_UsesBigEndianWordOrder()
    {
        // 1.0f = 0x3F800000: старшее слово 0x3F80, младшее 0x0000.
        Assert.Equal(((ushort)0x3F80, (ushort)0x0000), ModbusProtocol.ToRegisters(1.0f));
    }

    [Fact]
    public async Task Client_ReadsRegistersFromServer()
    {
        await using var server = StartServer(unitId: 7, registerCount: 10);
        server.WriteRegisters(2, [10, 20, 30]);
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);

        Assert.Equal(new ushort[] { 0, 10, 20, 30 }, await client.ReadHoldingRegistersAsync(7, 1, 4, default));

        // Одно соединение обслуживает несколько запросов подряд.
        server.WriteRegisters(2, [99]);
        Assert.Equal(new ushort[] { 99 }, await client.ReadHoldingRegistersAsync(7, 2, 1, default));
    }

    [Theory]
    [InlineData(1, 8, 4, ModbusExceptionCode.IllegalDataAddress)]
    [InlineData(2, 0, 1, ModbusExceptionCode.GatewayTargetDeviceFailedToRespond)]
    public async Task Server_ReturnsModbusExceptions(byte unitId, ushort address, ushort count, ModbusExceptionCode expected)
    {
        await using var server = StartServer(unitId: 1, registerCount: 10);
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);

        var error = await Assert.ThrowsAsync<ModbusException>(() => client.ReadHoldingRegistersAsync(unitId, address, count, default));

        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public async Task Client_RejectsInvalidCount()
    {
        await using var server = StartServer(unitId: 1, registerCount: 10);
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ReadHoldingRegistersAsync(1, 0, 0, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ReadHoldingRegistersAsync(1, 0, 126, default));
    }

    [Fact]
    public void RegisterMap_CoversPrimaryParametersOfPumpTwin()
    {
        var twin = TwinDocumentLoader.LoadFile(Path.Combine(TwinsDirectory, "pump-02.json")).Parametric;

        var primary = twin.Parameters.Where(p => p.Kind == ParameterKind.Primary).Select(p => p.Id);
        Assert.Equal(primary.Order(), PumpMotorRegisterMap.Addresses.Keys.Order());
    }

    [Fact]
    public async Task Adapter_ReadsSimulatedPumpOverModbus()
    {
        var port = FreeTcpPort();
        var simulator = new ModbusPumpSimulator(
            Options.Create(new ModbusSimulatorOptions { Port = port, Interval = TimeSpan.FromMilliseconds(50), Seed = 3 }),
            TimeProvider.System,
            NullLogger<ModbusPumpSimulator>.Instance);
        await simulator.StartAsync(default);
        try
        {
            var readings = await ReadUntilAllParametersAsync(Adapter(port));

            Assert.All(readings.Values, r => Assert.Equal("pump-02", r.DeviceId));
            Assert.InRange(readings["voltage"].Value, 370, 390);
            Assert.InRange(readings["speed"].Value, 1440, 1480);
            Assert.Equal("thermal", readings["winding_temperature"].AspectId);
        }
        finally
        {
            await simulator.StopAsync(default);
        }
    }

    [Fact]
    public async Task Adapter_ConnectsWhenDeviceAppearsLater()
    {
        var port = FreeTcpPort();
        using var timeout = new CancellationTokenSource(Timeout);
        var readings = Adapter(port).ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var next = readings.MoveNextAsync().AsTask();

        await Task.Delay(500, timeout.Token);
        Assert.False(next.IsCompleted);

        await using var server = new ModbusTcpServer(IPAddress.Loopback, port, 1, PumpMotorRegisterMap.RegisterCount);
        var (high, low) = ModbusProtocol.ToRegisters(380);
        server.WriteRegisters(0, [high, low]);
        server.Start();

        Assert.True(await next);
        Assert.Equal(("voltage", 380.0), (readings.Current.ParameterId, readings.Current.Value));
        await readings.DisposeAsync();
    }

    [Fact]
    public void Adapter_RejectsRegisterMapLargerThanOneRequest()
    {
        var options = Options.Create(new ModbusOptions
        {
            Devices = [new ModbusDeviceOptions
            {
                DeviceId = "pump-02",
                Registers = [new() { Address = 0, ParameterId = "a" }, new() { Address = 200, ParameterId = "b" }],
            }],
        });

        Assert.Throws<ArgumentException>(() => new ModbusDeviceAdapter(options, TimeProvider.System, NullLogger<ModbusDeviceAdapter>.Instance));
    }

    private static ModbusTcpServer StartServer(byte unitId, int registerCount)
    {
        var server = new ModbusTcpServer(IPAddress.Loopback, 0, unitId, registerCount);
        server.Start();
        return server;
    }

    private static ModbusDeviceAdapter Adapter(int port) => new(
        Options.Create(new ModbusOptions
        {
            Devices =
            [
                new ModbusDeviceOptions
                {
                    DeviceId = "pump-02",
                    Port = port,
                    PollInterval = TimeSpan.FromMilliseconds(50),
                    ReconnectDelay = TimeSpan.FromMilliseconds(100),
                    Registers = PumpMotorRegisterMap.Addresses
                        .Select(r => new ModbusRegisterOptions
                        {
                            Address = r.Value,
                            AspectId = r.Key == "winding_temperature" ? "thermal" : r.Key is "speed" or "vibration" ? "mechanical" : "electrical",
                            ParameterId = r.Key,
                        })
                        .ToList(),
                },
            ],
        }),
        TimeProvider.System,
        NullLogger<ModbusDeviceAdapter>.Instance);

    private static async Task<Dictionary<string, DeviceReading>> ReadUntilAllParametersAsync(ModbusDeviceAdapter adapter)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var readings = new Dictionary<string, DeviceReading>();
        await foreach (var reading in adapter.ReadAllAsync(timeout.Token))
        {
            readings[reading.ParameterId] = reading;
            if (readings.Count == PumpMotorRegisterMap.Addresses.Count)
                break;
        }

        return readings;
    }
}
