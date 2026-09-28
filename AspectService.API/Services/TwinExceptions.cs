namespace AspectService.API.Services;

/// <summary>Двойник или параметр не найден (HTTP 404).</summary>
public sealed class TwinNotFoundException(string message) : Exception(message);

/// <summary>Запрос нарушает ограничения модели (HTTP 400).</summary>
public sealed class TwinValidationException(string message) : Exception(message);
