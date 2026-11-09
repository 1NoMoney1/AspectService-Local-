using System.Net;
using AspectService.Infrastructure.Modbus;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Simulation;

/// <summary>Настройки симулятора двигателя с интерфейсом Modbus TCP (секция <c>ModbusSimulator</c>).</summary>
public sealed class ModbusSimulatorOptions
{
    public const string Section = "ModbusSimulator";

    public bool Enabled { get; set; } = true;

    public string DeviceId { get; set; } = "pump-02";

    /// <summary>Порт сервера; стандартный порт Modbus 502 требует прав администратора.</summary>
    public int Port { get; set; } = 5020;

    /// <summary>
    /// Адрес, на котором сервер принимает подключения: по умолчанию только локальные.
    /// В контейнере распределённой системы - <c>0.0.0.0</c>, чтобы его мог опрашивать шлюз Modbus.
    /// </summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    public byte UnitId { get; set; } = 1;

    /// <summary>Период обновления регистров.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);

    public int? Seed { get; set; }
}

/// <summary>
/// Симулируемый двигатель с контроллером Modbus TCP: сервер Modbus TCP, регистры
/// которого (<see cref="PumpMotorRegisterMap"/>) обновляются показаниями <see cref="PumpMotorModel"/>.
/// В отличие от MQTT, данные не отправляются, а читаются адаптером по запросу. В регистр уставки
/// частоты вращения клиент может записать новое значение (функция 0x10), остальные регистры только читаются.
/// </summary>
public sealed class ModbusPumpSimulator : BackgroundService, ISimulatedDevice
{
    private readonly object _sync = new();
    private readonly ModbusSimulatorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModbusPumpSimulator> _logger;
    private readonly PumpMotorModel _model;
    private ModbusTcpServer? _server;

    public ModbusPumpSimulator(IOptions<ModbusSimulatorOptions> options, TimeProvider timeProvider, ILogger<ModbusPumpSimulator> logger)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _model = new PumpMotorModel(_options.Seed);
    }

    public string DeviceId => _options.DeviceId;

    public string Protocol => "Modbus TCP";

    public bool Enabled => _options.Enabled;

    public PumpMotorFault Fault
    {
        get
        {
            lock (_sync)
                return _model.Fault;
        }
    }

    public void SetFault(PumpMotorFault fault)
    {
        lock (_sync)
            _model.Fault = fault;
        _logger.LogInformation("Симулятор {DeviceId}: неисправность {Fault}", DeviceId, fault);
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Симулятор Modbus выключен");
            return;
        }

        // Регистры заполняются до запуска сервера, чтобы первый же опрос не прочитал нули.
        _server = new ModbusTcpServer(
            IPAddress.Parse(_options.BindAddress), _options.Port, _options.UnitId, PumpMotorRegisterMap.RegisterCount, OnWrite);
        UpdateRegisters();
        _server.Start();
        _logger.LogInformation("Симулятор {DeviceId}: сервер Modbus TCP на порту {Port}", DeviceId, _server.Port);

        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // Хост может вызвать остановку повторно; сервер освобождается один раз.
        if (Interlocked.Exchange(ref _server, null) is { } server)
            await server.DisposeAsync();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.Interval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                UpdateRegisters();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Запись клиентом: принимается только уставка частоты вращения - пара регистров со значением float32.</summary>
    private ModbusExceptionCode? OnWrite(ushort address, ushort[] values)
    {
        var parameter = PumpMotorRegisterMap.Addresses.FirstOrDefault(r => r.Value == address).Key;
        if (parameter is null || !PumpMotorRegisterMap.Writable.Contains(parameter) || values.Length != 2)
            return ModbusExceptionCode.IllegalDataAddress;

        var value = ModbusProtocol.FromRegisters(values[0], values[1]);
        if (!float.IsFinite(value))
            return ModbusExceptionCode.IllegalDataValue;

        double accepted;
        lock (_sync)
        {
            _model.SpeedSetpoint = value;
            accepted = _model.SpeedSetpoint;
        }

        _logger.LogInformation("Симулятор {DeviceId}: по Modbus получена уставка частоты вращения {Setpoint} об/мин", DeviceId, accepted);
        return null;
    }

    private void UpdateRegisters()
    {
        IReadOnlyList<SimulatedReading> readings;
        lock (_sync)
            readings = _model.Step(_options.Interval);

        foreach (var reading in readings)
        {
            var (high, low) = ModbusProtocol.ToRegisters((float)reading.Value);
            _server!.WriteRegisters(PumpMotorRegisterMap.Addresses[reading.ParameterId], [high, low]);
        }
    }
}
