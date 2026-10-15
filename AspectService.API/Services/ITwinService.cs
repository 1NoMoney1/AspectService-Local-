using AspectService.API.Contracts;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.API.Services;

/// <summary>
/// Двойники для REST API. В монолите и на узле двойников это <see cref="TwinService"/> - двойники
/// этого процесса; в API-шлюзе распределённой системы - <see cref="Distributed.RemoteTwinService"/>,
/// который передаёт запрос узлу, ведущему двойник.
/// </summary>
/// <exception cref="TwinNotFoundException">Двойник или параметр не найден.</exception>
/// <exception cref="TwinValidationException">Запрос нарушает ограничения модели.</exception>
/// <exception cref="TwinUnavailableException">Узел, который ведёт двойник, недоступен.</exception>
public interface ITwinService
{
    Task<IReadOnlyList<TwinSummaryResponse>> GetTwinsAsync(CancellationToken cancellationToken);

    Task<TwinResponse> GetTwinAsync(string twinId, CancellationToken cancellationToken);

    Task<TwinQualityResponse> GetQualityAsync(string twinId, CancellationToken cancellationToken);

    Task<ParameterResponse> GetParameterAsync(string twinId, string parameterId, CancellationToken cancellationToken);

    Task<HistoryResponse> GetHistoryAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken);

    Task<ValueAtResponse> GetValueAtAsync(string twinId, string parameterId, DateTimeOffset at, CancellationToken cancellationToken);

    Task<ParameterResponse> SetExpertValueAsync(string twinId, string parameterId, double? value, CancellationToken cancellationToken);

    Task<ParameterResponse> SetCriterionAsync(
        string twinId,
        string parameterId,
        double warning,
        double critical,
        ThresholdDirection direction,
        CancellationToken cancellationToken);

    Task<ParameterResponse> RemoveCriterionAsync(string twinId, string parameterId, CancellationToken cancellationToken);
}
