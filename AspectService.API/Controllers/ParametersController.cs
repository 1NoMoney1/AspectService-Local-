using AspectService.API.Contracts;
using AspectService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace AspectService.API.Controllers;

/// <summary>
/// Параметры двойника: состояние, история, экспертные значения, критерии оценки, привязка к точке данных
/// устройства и команды устройству.
/// </summary>
[ApiController]
[Route("api/twins/{twinId}/parameters/{parameterId}")]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
public sealed class ParametersController : ControllerBase
{
    private readonly ITwinService _twins;

    public ParametersController(ITwinService twins)
    {
        _twins = twins;
    }

    /// <summary>Параметр P = ⟨P_Core, P_C, P_t⟩ и его оценка.</summary>
    /// <param name="twinId">Идентификатор двойника, например pump-01.</param>
    /// <param name="parameterId">Идентификатор параметра, например current.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpGet]
    public Task<ParameterResponse> Get(string twinId, string parameterId, CancellationToken cancellationToken) =>
        _twins.GetParameterAsync(twinId, parameterId, cancellationToken);

    /// <summary>
    /// История значений параметра, зафиксированных по таймеру или при изменении больше Δ_min.
    /// Значения старше окна в памяти читаются из файлов истории.
    /// </summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="from">Начало периода (включительно); если не задано, с первого значения.</param>
    /// <param name="to">Конец периода (включительно); если не задано, до последнего значения.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpGet("history")]
    public Task<HistoryResponse> GetHistory(
        string twinId,
        string parameterId,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken) =>
        _twins.GetHistoryAsync(twinId, parameterId, from, to, cancellationToken);

    /// <summary>Значение параметра на заданный момент, восстановленное интерполяцией истории.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="at">Момент времени, например 2026-09-28T12:00:00Z.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpGet("value")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<ValueAtResponse> GetValueAt(
        string twinId,
        string parameterId,
        [FromQuery, BindRequired] DateTimeOffset at,
        CancellationToken cancellationToken) =>
        _twins.GetValueAtAsync(twinId, parameterId, at, cancellationToken);

    /// <summary>Задаёт экспертное значение ve. Изменение записывается в JSON и действует после перезапуска.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="request">Новое значение; null сбрасывает ve.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpPut("expert")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<ParameterResponse> SetExpertValue(string twinId, string parameterId, ExpertValueRequest request, CancellationToken cancellationToken) =>
        _twins.SetExpertValueAsync(twinId, parameterId, request.Value, cancellationToken);

    /// <summary>Задаёт или заменяет критерий квалиметрической оценки. Изменение сохраняется в JSON.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="request">Пороги в единицах невязки и направление отклонения.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpPut("criterion")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<ParameterResponse> SetCriterion(string twinId, string parameterId, CriterionRequest request, CancellationToken cancellationToken) =>
        _twins.SetCriterionAsync(twinId, parameterId, request.Warning!.Value, request.Critical!.Value, request.Direction, cancellationToken);

    /// <summary>Удаляет критерий: параметр проверяется только на область определения. Изменение сохраняется в JSON.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpDelete("criterion")]
    public Task<ParameterResponse> RemoveCriterion(string twinId, string parameterId, CancellationToken cancellationToken) =>
        _twins.RemoveCriterionAsync(twinId, parameterId, cancellationToken);

    /// <summary>
    /// Привязывает первичный параметр к точке данных устройства (тегу): протокол, подключение, адрес и доступ.
    /// Адаптер протокола начинает опрос новой точки без перезапуска; привязка сохраняется в JSON.
    /// </summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="request">Точка данных, например { "protocol": "modbus", "device": "pump-02", "address": "8" }.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpPut("source")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<ParameterResponse> SetSource(string twinId, string parameterId, SourceRequest request, CancellationToken cancellationToken) =>
        _twins.SetSourceAsync(twinId, parameterId, request, cancellationToken);

    /// <summary>Снимает привязку: параметр остаётся в модели, но значения от устройства в него больше не поступают.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpDelete("source")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<ParameterResponse> RemoveSource(string twinId, string parameterId, CancellationToken cancellationToken) =>
        _twins.SetSourceAsync(twinId, parameterId, null, cancellationToken);

    /// <summary>
    /// Передаёт устройству новое значение параметра - обратная связь модель → объект. Точка данных должна быть
    /// доступна для записи (access: ReadWrite), а значение - входить в область определения. Устройство
    /// подтверждает команду: новое значение приходит обычным измерением.
    /// </summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра, например speed_setpoint.</param>
    /// <param name="request">Новое значение, например { "value": 1400 }.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpPost("command")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CommandResponse>> SendCommand(string twinId, string parameterId, CommandRequest request, CancellationToken cancellationToken) =>
        Accepted(await _twins.SendCommandAsync(twinId, parameterId, request.Value!.Value, cancellationToken));

    /// <summary>Удаляет параметр, добавленный через API. Параметры из описания двойника не удаляются.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="parameterId">Идентификатор параметра.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Remove(string twinId, string parameterId, CancellationToken cancellationToken)
    {
        await _twins.RemoveParameterAsync(twinId, parameterId, cancellationToken);
        return NoContent();
    }
}
