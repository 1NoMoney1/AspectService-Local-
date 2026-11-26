using AspectService.Infrastructure.Modbus;
using AspectService.Infrastructure.Sources;

namespace AspectService.API.Distributed;

public static class ModbusPointEndpoint
{
    /// <summary>Показывает маршрут по текущей таблице привязок того процесса, который опрашивает Modbus.</summary>
    public static void MapModbusPoint(this WebApplication app) =>
        app.MapGet("/api/modbus/point", Resolve)
            .WithSummary("Найти точку Modbus по DID устройства и тегу (идентификатору параметра)")
            .Produces<ModbusPoint>().ProducesProblem(404).ProducesProblem(409);

    private static IResult Resolve(string did, string tag, ModbusDeviceDirectory devices, SourceRegistry sources)
    {
        var device = devices.Find(did);
        if (device is null || device.Did != did)
            return Results.Problem($"DID «{did}» не зарегистрирован.", statusCode: 404);

        var bindings = sources.For(SourceProtocols.Modbus)
            .Where(b => b.ParameterId == tag && devices.Find(b.Device) == device).ToList();
        if (bindings.Count == 0)
            return Results.Problem($"Тег «{tag}» устройства «{did}» не найден.", statusCode: 404);
        if (bindings.Count > 1)
            return Results.Problem($"Тег «{tag}» используется несколькими двойниками устройства «{did}».", statusCode: 409);

        var binding = bindings[0];
        var source = binding.Source;
        if (!ModbusProtocol.TryParsePoint(source.Address, source.Format, out var register, out var format))
            return Results.Problem($"Некорректная привязка тега «{tag}».", statusCode: 409);

        return Results.Ok(new ModbusPoint(did, tag, binding.TwinId, device.Host, device.Port, device.UnitId,
            register, register + ModbusProtocol.RegisterCount(format) - 1,
            format.ToString().ToLowerInvariant(), source.Scale, source.Access.ToString()));
    }

    public sealed record ModbusPoint(string Did, string Tag, string TwinId, string Host, int Port, byte UnitId,
        ushort FirstRegister, int LastRegister, string Format, double Scale, string Access);
}
