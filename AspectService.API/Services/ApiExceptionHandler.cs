using Microsoft.AspNetCore.Diagnostics;

namespace AspectService.API.Services;

/// <summary>Преобразует ошибки сервиса двойников в ответы ProblemDetails (404, 400 и 503).</summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problemDetails;

    public ApiExceptionHandler(IProblemDetailsService problemDetails)
    {
        _problemDetails = problemDetails;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            TwinNotFoundException => (StatusCodes.Status404NotFound, "Не найдено"),
            TwinValidationException => (StatusCodes.Status400BadRequest, "Некорректный запрос"),
            TwinUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Узел недоступен"),
            _ => (0, null),
        };
        if (status == 0)
            return false;

        httpContext.Response.StatusCode = status;
        return await _problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = status, Title = title, Detail = exception.Message },
        });
    }
}
