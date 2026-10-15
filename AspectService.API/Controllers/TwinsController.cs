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
}
