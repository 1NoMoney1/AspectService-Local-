using AspectService.API.Contracts;
using AspectService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace AspectService.API.Controllers;

/// <summary>Параметры двойника: состояние, история, экспертные значения и критерии оценки.</summary>
[ApiController]
[Route("api/twins/{twinId}/parameters/{parameterId}")]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status404NotFound)]
public sealed class ParametersController : ControllerBase
{
    private readonly TwinService _twins;

    public ParametersController(TwinService twins)
    {
        _twins = twins;
    }

    /// <summary>Параметр P = ⟨P_Core, P_C, P_t⟩ и его оценка.</summary>
    /// <param name="twinId">Идентификатор двойника, например pump-01.</param>
    /// <param name="parameterId">Идентификатор параметра, например current.</param>
    [HttpGet]
    public ParameterResponse Get(string twinId, string parameterId) => _twins.GetParameter(twinId, parameterId);

    /// <summary>История значений параметра, зафиксированных по таймеру или при изменении больше Δ_min.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="from">Начало периода (включительно); если не задано, с первого значения.</param>
    /// <param name="to">Конец периода (включительно); если не задано, до последнего значения.</param>
    [HttpGet("history")]
    public HistoryResponse GetHistory(string twinId, string parameterId, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to) =>
        _twins.GetHistory(twinId, parameterId, from, to);

    /// <summary>Значение параметра на заданный момент, восстановленное интерполяцией истории.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="at">Момент времени, например 2026-09-28T12:00:00Z.</param>
    [HttpGet("value")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ValueAtResponse GetValueAt(string twinId, string parameterId, [FromQuery, BindRequired] DateTimeOffset at) =>
        _twins.GetValueAt(twinId, parameterId, at);

    /// <summary>Задаёт экспертное значение ve.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="request">Новое значение; null сбрасывает ve.</param>
    [HttpPut("expert")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ParameterResponse SetExpertValue(string twinId, string parameterId, ExpertValueRequest request) =>
        _twins.SetExpertValue(twinId, parameterId, request.Value);

    /// <summary>Задаёт или заменяет критерий квалиметрической оценки.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="request">Пороги в единицах невязки и направление отклонения.</param>
    [HttpPut("criterion")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ParameterResponse SetCriterion(string twinId, string parameterId, CriterionRequest request) =>
        _twins.SetCriterion(twinId, parameterId, request.Warning!.Value, request.Critical!.Value, request.Direction);

    /// <summary>Удаляет критерий: параметр проверяется только на область определения.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    [HttpDelete("criterion")]
    public ParameterResponse RemoveCriterion(string twinId, string parameterId) =>
        _twins.RemoveCriterion(twinId, parameterId);
}
