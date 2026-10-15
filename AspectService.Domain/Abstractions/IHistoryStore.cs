using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Abstractions;

/// <summary>Зафиксированное значение параметра двойника.</summary>
public readonly record struct HistoryRecord(string TwinId, string ParameterId, ParameterSample Sample);

/// <summary>
/// Долговременное хранилище истории параметров ⋃V(t_i): переживает перезапуск сервиса
/// и хранит значения, которые уже вытеснены из памяти.
/// </summary>
public interface IHistoryStore
{
    Task AppendAsync(IReadOnlyCollection<HistoryRecord> records, CancellationToken cancellationToken);

    /// <summary>Значения за период (границы включаются) в порядке времени.</summary>
    Task<IReadOnlyList<ParameterSample>> GetAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken);

    /// <summary>Последнее значение не позже <paramref name="at"/> и первое значение после него.</summary>
    Task<(ParameterSample? Before, ParameterSample? After)> GetNeighborsAsync(
        string twinId,
        string parameterId,
        DateTimeOffset at,
        CancellationToken cancellationToken);
}
