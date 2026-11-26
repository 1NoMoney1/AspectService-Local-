using System.Net;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Simulation;
using AspectService.Infrastructure.Sources;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

public class ModbusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("pump-02")]
    [InlineData("did:example:")]
    [InlineData("did:example:pump-02#speed")]
    public void Directory_RejectsMalformedDeviceDid(string did)
    {
        var device = new ModbusDeviceOptions { DeviceId = "pump-02", Did = did };
        Assert.Throws<ArgumentException>(() => new ModbusDeviceDirectory(Options.Create(new ModbusOptions { Devices = [device] })));
    }

    [Fact]
    public void Directory_RejectsTwoConnectionsWithTheSameDid()
    {
        var first = new ModbusDeviceOptions { DeviceId = "first", Did = "did:example:pump" };
        var second = new ModbusDeviceOptions { DeviceId = "second", Did = first.Did };
        Assert.Throws<ArgumentException>(() => new ModbusDeviceDirectory(Options.Create(new ModbusOptions { Devices = [first, second] })));
    }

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
    public async Task Client_WritesRegisters_WhenServerAcceptsThem()
    {
        var written = new List<(ushort Address, ushort[] Values)>();
        await using var server = new ModbusTcpServer(IPAddress.Loopback, 0, 1, 10, (address, values) =>
        {
            written.Add((address, values));
            return address == 4 ? null : ModbusExceptionCode.IllegalDataAddress;
        });
        server.Start();
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);

        await client.WriteRegistersAsync(1, 4, [0x3F80, 0x0000], default);
        var rejected = await Assert.ThrowsAsync<ModbusException>(() => client.WriteRegistersAsync(1, 0, [1, 2], default));

        Assert.Equal(new ushort[] { 0x3F80, 0x0000 }, await client.ReadHoldingRegistersAsync(1, 4, 2, default));
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, rejected.Code);
        Assert.Equal([(ushort)4, (ushort)0], written.Select(w => w.Address));
        Assert.Equal(new ushort[] { 0, 0 }, await client.ReadHoldingRegistersAsync(1, 0, 2, default));
    }

    [Fact]
    public async Task Server_WithoutWriteHandler_RejectsWrites()
    {
        await using var server = StartServer(unitId: 1, registerCount: 10);
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);

        var error = await Assert.ThrowsAsync<ModbusException>(() => client.WriteRegistersAsync(1, 0, [1, 2], default));

        Assert.Equal(ModbusExceptionCode.IllegalFunction, error.Code);
    }

    [Theory]
    [InlineData("0", null, true)]
    [InlineData("12", "float32", true)]
    [InlineData("65534", null, true)]
    [InlineData("65535", null, false)]
    [InlineData("65535", "uint16", true)]
    [InlineData("65535", "int32", false)]
    [InlineData("-1", null, false)]
    [InlineData("HR8", null, false)]
    [InlineData("", null, false)]
    [InlineData("8", "double", false)]
    [InlineData("8", "1", false)]
    public void Point_IsFirstRegisterAndFormat_AndFitsAddressSpace(string address, string? format, bool valid)
    {
        Assert.Equal(valid, ModbusProtocol.TryParsePoint(address, format, out _, out _));
    }

    [Theory]
    [InlineData(ModbusFormat.Int16, -40, new ushort[] { 0xFFD8 })]
    [InlineData(ModbusFormat.UInt16, 65535, new ushort[] { 0xFFFF })]
    [InlineData(ModbusFormat.Int32, -2, new ushort[] { 0xFFFF, 0xFFFE })]
    [InlineData(ModbusFormat.UInt32, 70000, new ushort[] { 0x0001, 0x1170 })]
    [InlineData(ModbusFormat.Float32, 1, new ushort[] { 0x3F80, 0x0000 })]
    public void Formats_RoundTrip(ModbusFormat format, double value, ushort[] registers)
    {
        Assert.Equal(registers, ModbusProtocol.Encode(format, value));
        Assert.Equal(value, ModbusProtocol.Decode(format, registers));
    }

    [Theory]
    [InlineData(ModbusFormat.Int16, 40000)]
    [InlineData(ModbusFormat.UInt16, -1)]
    [InlineData(ModbusFormat.UInt32, double.NaN)]
    public void IntegerFormats_RejectValuesOutOfRange(ModbusFormat format, double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusProtocol.Encode(format, value));
    }

    [Fact]
    public async Task Adapter_ReadsAndWritesIntegerPointsWithScale()
    {
        // Устройство стороннего производителя: температура в десятых долях градуса (int16) и счётчик пусков (uint32).
        await using var server = new ModbusTcpServer(IPAddress.Loopback, 0, 1, 10, (_, _) => null);
        server.WriteRegisters(3, [unchecked((ushort)-125)]);
        server.WriteRegisters(4, [0x0001, 0x1170]);
        server.Start();

        var temperature = new DataSource("modbus", "3", access: DataAccess.ReadWrite, format: "int16", scale: 0.1);
        var sources = new SourceRegistry();
        sources.Set(new SourceBinding("pump-02", "thermal", "temperature", temperature));
        sources.Set(new SourceBinding("pump-02", "mechanical", "starts", new DataSource("modbus", "4", format: "uint32")));
        var adapter = Adapter(server.Port, sources);
        using var timeout = new CancellationTokenSource(Timeout);
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

        var values = new Dictionary<string, double>();
        while (values.Count < 2 && await readings.MoveNextAsync())
            values[readings.Current.ParameterId] = readings.Current.Value;
        Assert.Equal(-12.5, values["temperature"], 9);
        Assert.Equal(70000, values["starts"]);

        await adapter.WriteAsync(new DeviceCommand("pump-02", "thermal", "temperature", temperature, 21.5), timeout.Token);
        using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", server.Port, TimeSpan.FromSeconds(2), default);
        Assert.Equal(new ushort[] { 215 }, await client.ReadHoldingRegistersAsync(1, 3, 1, default));

        var tooLarge = await Assert.ThrowsAsync<DeviceCommandException>(
            () => adapter.WriteAsync(new DeviceCommand("pump-02", "thermal", "temperature", temperature, 5000), timeout.Token));
        Assert.Contains("не помещается", tooLarge.Message);
    }

    [Fact]
    public async Task Check_RejectsUnknownConnectionAndPointsDeviceDoesNotHave_ButAcceptsUnreachableDevice()
    {
        await using var server = StartServer(unitId: 1, registerCount: 16);
        var adapter = Adapter(server.Port);

        await adapter.CheckAsync("pump-02", new DataSource("modbus", "14"), default);
        await adapter.CheckAsync("pump-02", new DataSource("modbus", "15", format: "uint16"), default);

        var noConnection = await Assert.ThrowsAsync<DataSourceException>(
            () => adapter.CheckAsync("pump-02", new DataSource("modbus", "14", "pump-03"), default));
        Assert.Contains("«pump-03» не настроено", noConnection.Message);
        Assert.Contains("pump-02", noConnection.Message);

        var noRegister = await Assert.ThrowsAsync<DataSourceException>(
            () => adapter.CheckAsync("pump-02", new DataSource("modbus", "15"), default));
        Assert.Contains("регистры 15-16", noRegister.Message);

        // Устройство выключено: проверить точку нельзя, привязку можно настроить заранее.
        await Adapter(FreeTcpPort()).CheckAsync("pump-02", new DataSource("modbus", "500"), default);
    }

    [Fact]
    public void PumpDescription_BindsParametersToRegistersFromDeviceDocumentation()
    {
        var model = TwinDocumentLoader.LoadFile(Path.Combine(TwinsDirectory, "pump-02.json"));
        var bindings = SourceRegistry.FromModels([model]).All;

        // Датчик температуры подшипника есть у контроллера, но в описании двойника не используется.
        Assert.False(model.Parametric.TryGetParameter("bearing_temperature", out _));

        // Каждый первичный параметр привязан к регистру из карты контроллера, а запись разрешена только там, где её принимает устройство.
        var primary = model.Parametric.Parameters.Where(p => p.Kind == ParameterKind.Primary).Select(p => p.Id);
        Assert.Equal(primary.Order(), bindings.Select(b => b.ParameterId).Order());
        Assert.All(bindings, b =>
        {
            Assert.Equal(SourceProtocols.Modbus, b.Source.Protocol);
            Assert.Equal("did:key:z6MkwCVD2XuVMMuDRXaqQL94ZHLZUh1HU6ksZbSMSGFTkq4X", b.Device);
            Assert.Equal(PumpMotorRegisterMap.Addresses[b.ParameterId].ToString(), b.Source.Address);
            Assert.Equal(PumpMotorRegisterMap.Writable.Contains(b.ParameterId), b.Source.Writable);
        });
    }

    [Fact]
    public async Task Adapter_ReadsSimulatedPumpOverModbus()
    {
        var port = FreeTcpPort();
        var simulator = Simulator(port);
        await simulator.StartAsync(default);
        try
        {
            var readings = await ReadUntilAllParametersAsync(Adapter(port));

            Assert.All(readings.Values, r => Assert.Equal("pump-02", r.DeviceId));
            Assert.InRange(readings["voltage"].Value, 370, 390);
            Assert.InRange(readings["speed"].Value, 1440, 1480);
            Assert.Equal(1460, readings["speed_setpoint"].Value);
            Assert.Equal("thermal", readings["winding_temperature"].AspectId);
        }
        finally
        {
            await simulator.StopAsync(default);
        }
    }

    [Fact]
    public async Task Adapter_WritesSetpoint_AndDeviceConfirmsItInNextReadings()
    {
        var port = FreeTcpPort();
        var simulator = Simulator(port);
        await simulator.StartAsync(default);
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            var adapter = Adapter(port);
            var setpoint = Pump02Source("speed_setpoint");
            await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            Assert.True(await readings.MoveNextAsync());

            await adapter.WriteAsync(new DeviceCommand("pump-02", "mechanical", "speed_setpoint", setpoint, 1200), timeout.Token);

            // Устройство подтверждает уставку, а скорость с темпом разгона преобразователя уходит вниз.
            var confirmed = false;
            double? speed = null;
            while (await readings.MoveNextAsync() && !(confirmed && speed < 1400))
            {
                var reading = readings.Current;
                if (reading.ParameterId == "speed_setpoint")
                    confirmed = reading.Value == 1200;
                if (reading.ParameterId == "speed" && confirmed)
                    speed = reading.Value;
            }

            Assert.True(confirmed);
            Assert.InRange(speed!.Value, 1150, 1400);
        }
        finally
        {
            await simulator.StopAsync(default);
        }
    }

    [Fact]
    public async Task Adapter_ReportsCommandRejectedByDevice()
    {
        var port = FreeTcpPort();
        var simulator = Simulator(port);
        await simulator.StartAsync(default);
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            var adapter = Adapter(port);
            await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            Assert.True(await readings.MoveNextAsync());

            // Регистр частоты вращения - измерение: контроллер не даёт его записать.
            var speed = new DataSource("modbus", "8", "pump-02", DataAccess.ReadWrite);
            var error = await Assert.ThrowsAsync<DeviceCommandException>(
                () => adapter.WriteAsync(new DeviceCommand("pump-02", "mechanical", "speed", speed, 1000), timeout.Token));

            Assert.Contains("отклонило", error.Message);
        }
        finally
        {
            await simulator.StopAsync(default);
        }
    }

    [Fact]
    public async Task Adapter_ReportsCommandWhenDeviceIsUnreachable()
    {
        var adapter = Adapter(FreeTcpPort());
        using var stop = new CancellationTokenSource(Timeout);
        var polling = Task.Run(async () =>
        {
            await foreach (var _ in adapter.ReadAllAsync(stop.Token))
            {
            }
        });

        var error = await Assert.ThrowsAsync<DeviceCommandException>(
            () => adapter.WriteAsync(new DeviceCommand("pump-02", "mechanical", "speed_setpoint", Pump02Source("speed_setpoint"), 1200), stop.Token));

        Assert.Contains("нет связи", error.Message);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => polling);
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
    public async Task Adapter_ReadsPointsSpreadBeyondOneRequest_AndFollowsBindingChanges()
    {
        await using var server = StartServer(unitId: 1, registerCount: 300);
        server.WriteRegisters(0, [.. Registers(10)]);
        server.WriteRegisters(200, [.. Registers(20)]);
        server.WriteRegisters(250, [.. Registers(30)]);

        var sources = new SourceRegistry();
        sources.Set(new SourceBinding("pump-02", "electrical", "a", new DataSource("modbus", "0")));
        sources.Set(new SourceBinding("pump-02", "electrical", "b", new DataSource("modbus", "200")));
        var adapter = Adapter(server.Port, sources);
        using var timeout = new CancellationTokenSource(Timeout);
        await using var readings = adapter.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

        var values = new Dictionary<string, double>();
        while (values.Count < 2 && await readings.MoveNextAsync())
            values[readings.Current.ParameterId] = readings.Current.Value;
        Assert.Equal(new Dictionary<string, double> { ["a"] = 10, ["b"] = 20 }, values);

        // Новая привязка начинает опрашиваться без перезапуска адаптера.
        sources.Set(new SourceBinding("pump-02", "electrical", "b", new DataSource("modbus", "250")));
        while (await readings.MoveNextAsync() && !(readings.Current.ParameterId == "b" && readings.Current.Value == 30))
        {
        }

        Assert.Equal(30, readings.Current.Value);

        static ushort[] Registers(float value)
        {
            var (high, low) = ModbusProtocol.ToRegisters(value);
            return [high, low];
        }
    }

    private static ModbusTcpServer StartServer(byte unitId, int registerCount)
    {
        var server = new ModbusTcpServer(IPAddress.Loopback, 0, unitId, registerCount);
        server.Start();
        return server;
    }

    private static ModbusPumpSimulator Simulator(int port) => new(
        Options.Create(new ModbusSimulatorOptions { Port = port, Interval = TimeSpan.FromMilliseconds(50), Seed = 3 }),
        TimeProvider.System,
        NullLogger<ModbusPumpSimulator>.Instance);

    /// <summary>Адаптер с привязками из описания pump-02 и подключением к серверу на заданном порту.</summary>
    private static ModbusDeviceAdapter Adapter(int port, SourceRegistry? sources = null) => new(
        new ModbusDeviceDirectory(Options.Create(new ModbusOptions
        {
            Devices =
            [
                new ModbusDeviceOptions
                {
                    DeviceId = "pump-02",
                    Did = "did:key:z6MkwCVD2XuVMMuDRXaqQL94ZHLZUh1HU6ksZbSMSGFTkq4X",
                    Port = port,
                    PollInterval = TimeSpan.FromMilliseconds(50),
                    Timeout = TimeSpan.FromMilliseconds(500),
                    ReconnectDelay = TimeSpan.FromMilliseconds(100),
                },
            ],
        })),
        sources ?? SourceRegistry.FromModels([TwinDocumentLoader.LoadFile(Path.Combine(TwinsDirectory, "pump-02.json"))]),
        TimeProvider.System,
        NullLogger<ModbusDeviceAdapter>.Instance);

    private static DataSource Pump02Source(string parameterId) =>
        SourceRegistry.FromModels([TwinDocumentLoader.LoadFile(Path.Combine(TwinsDirectory, "pump-02.json"))]).All
            .Single(b => b.ParameterId == parameterId).Source;

    private static async Task<Dictionary<string, DeviceReading>> ReadUntilAllParametersAsync(ModbusDeviceAdapter adapter)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var readings = new Dictionary<string, DeviceReading>();
        await foreach (var reading in adapter.ReadAllAsync(timeout.Token))
        {
            readings[reading.ParameterId] = reading;
            if (readings.Count == PumpMotorRegisterMap.Addresses.Count - 1)
                break;
        }

        return readings;
    }
}
