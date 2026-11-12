using AspectService.API.Contracts;
using AspectService.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace AspectService.API.Controllers;

/// <summary>Цифровые двойники и их квалиметрическая оценка.</summary>
[ApiController]
[Route("api/twins")]
[Produces("application/json")]
public sealed class TwinsController : ControllerBase
{
    private readonly ITwinService _twins;

    public TwinsController(ITwinService twins)
    {
        _twins = twins;
    }

    /// <summary>Список двойников с общей оценкой.</summary>
    [HttpGet]
    public Task<IReadOnlyList<TwinSummaryResponse>> GetTwins(CancellationToken cancellationToken) =>
        _twins.GetTwinsAsync(cancellationToken);

    /// <summary>Двойник: аспекты, параметры, текущие значения, невязки и оценки.</summary>
    /// <param name="twinId">Идентификатор двойника, например pump-01.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpGet("{twinId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<TwinResponse> GetTwin(string twinId, CancellationToken cancellationToken) =>
        _twins.GetTwinAsync(twinId, cancellationToken);

    /// <summary>Квалиметрическая оценка двойника по всем параметрам.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    [HttpGet("{twinId}/quality")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<TwinQualityResponse> GetQuality(string twinId, CancellationToken cancellationToken) =>
        _twins.GetQualityAsync(twinId, cancellationToken);

    /// <summary>
    /// Добавляет к двойнику параметр. Описание - в том же формате, что в файле двойника (Twins/*.json);
    /// поле source привязывает параметр к точке данных устройства, и её опрос начинается без перезапуска.
    /// Параметр сохраняется в JSON и восстанавливается при перезапуске.
    /// </summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    /// <param name="request">Аспект и описание параметра.</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    /// <remarks>
    /// Пример: температура подшипника двигателя pump-02, которую контроллер выдаёт в регистрах 14-15.
    ///
    ///     {
    ///       "aspectId": "thermal",
    ///       "parameter": {
    ///         "id": "bearing_temperature", "name": "Температура подшипника",
    ///         "min": -40, "max": 150, "dimension": "°C", "expert": 55, "measure": "absolute",
    ///         "fixation": { "interval": "00:00:10", "deltaMin": 0.5 },
    ///         "quality": { "warning": 15, "critical": 30, "direction": "Upper" },
    ///         "source": { "protocol": "modbus", "device": "pump-02", "address": "14" }
    ///       }
    ///     }
    /// </remarks>
    [HttpPost("{twinId}/parameters")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ParameterResponse>> AddParameter(string twinId, AddParameterRequest request, CancellationToken cancellationToken)
    {
        var parameter = await _twins.AddParameterAsync(twinId, request, cancellationToken);
        return Created($"/api/twins/{Uri.EscapeDataString(twinId)}/parameters/{Uri.EscapeDataString(parameter.Id)}", parameter);
    }
}
