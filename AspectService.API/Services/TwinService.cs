using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AspectService.API.Contracts;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;

namespace AspectService.API.Services;

/// <summary>Результат приёма измерения.</summary>
public enum IngestionOutcome
{
    /// <summary>Измерение принято.</summary>
    Applied,

    /// <summary>Измерение устарело и проигнорировано.</summary>
    Stale,

    /// <summary>Нет двойника с идентификатором устройства.</summary>
    UnknownTwin,

    /// <summary>У двойника нет такого параметра.</summary>
    UnknownParameter,

    /// <summary>Параметр относится к другому аспекту, чем указано в топике.</summary>
    AspectMismatch,

    /// <summary>Параметр вторичный: его значение вычисляет Eval, а не датчик.</summary>
    SecondaryParameter,

    /// <summary>Значение не соответствует типу параметра.</summary>
    InvalidValue,
}

/// <summary>
/// Единая точка доступа к двойникам для API и приёма измерений. Модели не потокобезопасны,
/// поэтому любое обращение к модели выполняется под её блокировкой, а наружу отдаются
/// только неизменяемые ответы.
/// </summary>
public sealed partial class TwinService
{
    private readonly ITwinRepository _repository;
    private readonly ConcurrentDictionary<string, object> _locks = new();

    public TwinService(ITwinRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<TwinSummaryResponse> GetTwins() =>
        _repository.GetAll().Select(model => Locked(model, TwinMapper.ToSummary)).ToList();

    public TwinResponse GetTwin(string twinId) => Use(twinId, TwinMapper.ToTwin);

    public TwinQualityResponse GetQuality(string twinId) => Use(twinId, TwinMapper.ToQuality);

    public ParameterResponse GetParameter(string twinId, string parameterId) =>
        Use(twinId, model => TwinMapper.ToParameter(model, FindParameter(model, parameterId)));

    public HistoryResponse GetHistory(string twinId, string parameterId, DateTimeOffset? from, DateTimeOffset? to) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            var samples = parameter.Temporal.History
                .Where(s => (from is null || s.Timestamp >= from) && (to is null || s.Timestamp <= to))
                .Select(TwinMapper.ToSample)
                .ToList();
            return new HistoryResponse(twinId, parameterId, parameter.Core.Dimension, samples);
        });

    public ValueAtResponse GetValueAt(string twinId, string parameterId, DateTimeOffset at) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            return new ValueAtResponse(twinId, parameterId, at, parameter.ValueAt(at), parameter.Core.Dimension);
        });

    public ParameterResponse SetExpertValue(string twinId, string parameterId, double? value) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            Validate(() => model.Parametric.SetExpertValue(parameterId, value));
            return TwinMapper.ToParameter(model, parameter);
        });

    public ParameterResponse SetCriterion(string twinId, string parameterId, double warning, double critical, ThresholdDirection direction) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            Validate(() => model.SetCriterion(new QualityCriterion(parameterId, warning, critical, direction)));
            return TwinMapper.ToParameter(model, parameter);
        });

    public ParameterResponse RemoveCriterion(string twinId, string parameterId) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            model.RemoveCriterion(parameterId);
            return TwinMapper.ToParameter(model, parameter);
        });

    /// <summary>Применяет измерение от устройства к двойнику с тем же идентификатором.</summary>
    public IngestionOutcome Apply(DeviceReading reading)
    {
        if (_repository.Find(reading.DeviceId) is not { } model)
            return IngestionOutcome.UnknownTwin;

        return Locked(model, m =>
        {
            if (!m.Parametric.TryGetParameter(reading.ParameterId, out var parameter))
                return IngestionOutcome.UnknownParameter;
            if (!m.Parametric.Aspects.Any(a => a.Id == reading.AspectId && a.Parameters.Contains(parameter)))
                return IngestionOutcome.AspectMismatch;
            if (parameter.Kind != ParameterKind.Primary)
                return IngestionOutcome.SecondaryParameter;

            try
            {
                return m.Parametric.ApplyReading(reading.ParameterId, reading.Value, reading.Timestamp)
                    ? IngestionOutcome.Applied
                    : IngestionOutcome.Stale;
            }
            catch (ArgumentException)
            {
                return IngestionOutcome.InvalidValue;
            }
        });
    }

    /// <summary>Срабатывание таймера фиксации для всех двойников.</summary>
    public void Tick(DateTimeOffset now)
    {
        foreach (var model in _repository.GetAll())
            Locked(model, m => m.Parametric.Tick(now));
    }

    private T Use<T>(string twinId, Func<ComplexModel, T> action)
    {
        var model = _repository.Find(twinId) ?? throw new TwinNotFoundException($"Двойник «{twinId}» не найден.");
        return Locked(model, action);
    }

    private T Locked<T>(ComplexModel model, Func<ComplexModel, T> action)
    {
        lock (_locks.GetOrAdd(model.Id, _ => new object()))
            return action(model);
    }

    private static Parameter FindParameter(ComplexModel model, string parameterId) =>
        model.Parametric.TryGetParameter(parameterId, out var parameter)
            ? parameter
            : throw new TwinNotFoundException($"Параметр «{parameterId}» у двойника «{model.Id}» не найден.");

    /// <summary>Превращает ошибку проверки в модели в ошибку запроса с понятным текстом.</summary>
    private static void Validate(Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException ex)
        {
            // Сообщение ArgumentException содержит служебный хвост «(Parameter 'x')» и строку
            // с фактическим значением; клиенту нужна только первая часть.
            var firstLine = ex.Message.Split('\n')[0].TrimEnd('\r');
            throw new TwinValidationException(ParameterSuffix().Replace(firstLine, ""));
        }
    }

    [GeneratedRegex(@"\s*\(Parameter '[^']*'\)$")]
    private static partial Regex ParameterSuffix();
}
