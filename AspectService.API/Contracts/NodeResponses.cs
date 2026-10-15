using AspectService.Infrastructure.Distributed;

namespace AspectService.API.Contracts;

/// <summary>Узел системы: монолит или процесс распределённой системы.</summary>
/// <param name="Id">Идентификатор узла.</param>
/// <param name="Role">Роль: Monolith, Broker, Devices, ModbusGateway, Twins, History или Gateway.</param>
/// <param name="Online">Есть ли у узла связь с брокером (по LWT).</param>
/// <param name="Url">Адрес REST API узла двойников.</param>
/// <param name="Twins">Двойники, которые ведёт узел.</param>
/// <param name="Simulators">Симуляторы устройств на узле.</param>
public sealed record NodeResponse(
    string Id,
    NodeRole Role,
    bool Online,
    string? Url,
    IReadOnlyList<string> Twins,
    IReadOnlyList<string> Simulators);
