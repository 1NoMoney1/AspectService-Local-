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
    private readonly TwinService _twins;

    public TwinsController(TwinService twins)
    {
        _twins = twins;
    }

    /// <summary>Список двойников с общей оценкой.</summary>
    [HttpGet]
    public IReadOnlyList<TwinSummaryResponse> GetTwins() => _twins.GetTwins();

    /// <summary>Двойник: аспекты, параметры, текущие значения, невязки и оценки.</summary>
    /// <param name="twinId">Идентификатор двойника, например pump-01.</param>
    [HttpGet("{twinId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public TwinResponse GetTwin(string twinId) => _twins.GetTwin(twinId);

    /// <summary>Квалиметрическая оценка двойника по всем параметрам.</summary>
    /// <param name="twinId">Идентификатор двойника.</param>
    [HttpGet("{twinId}/quality")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public TwinQualityResponse GetQuality(string twinId) => _twins.GetQuality(twinId);
}
