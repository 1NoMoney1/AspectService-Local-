using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AspectService.API.Contracts;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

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
/// <remarks>
/// В памяти хранится только недавняя история (<see cref="HistoryOptions.MemoryRetention"/>);
/// запросы за более ранний период дополняются значениями из <see cref="IHistoryStore"/>.
/// Изменённые через API экспертные значения и критерии сохраняются в <see cref="ITwinSettingsStore"/>.
/// </remarks>
public sealed partial class TwinService
{
    private readonly ITwinRepository _repository;
    private readonly IHistoryStore _store;
    private readonly ITwinSettingsStore _settings;
    private readonly bool _historyStored;
    private readonly ConcurrentDictionary<string, object> _locks = new();

    public TwinService(ITwinRepository repository, IHistoryStore store, ITwinSettingsStore settings, IOptions<HistoryOptions> history)
    {
        _repository = repository;
        _store = store;
        _settings = settings;
        _historyStored = history.Value.Enabled;
    }

    public IReadOnlyList<TwinSummaryResponse> GetTwins() =>
        _repository.GetAll().Select(model => Locked(model, TwinMapper.ToSummary)).ToList();

    public TwinResponse GetTwin(string twinId) => Use(twinId, TwinMapper.ToTwin);

    public TwinQualityResponse GetQuality(string twinId) => Use(twinId, TwinMapper.ToQuality);

    public ParameterResponse GetParameter(string twinId, string parameterId) =>
        Use(twinId, model => TwinMapper.ToParameter(model, FindParameter(model, parameterId)));

    public async Task<HistoryResponse> GetHistoryAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var (samples, oldestInMemory, dimension) = Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            var history = parameter.Temporal.History;
            var inPeriod = history.Where(s => (from is null || s.Timestamp >= from) && (to is null || s.Timestamp <= to)).ToList();
            return (inPeriod, history.Count > 0 ? history[0].Timestamp : (DateTimeOffset?)null, parameter.Core.Dimension);
        });

        // Часть периода раньше окна в памяти читается из файлов истории.
        if (_historyStored && (oldestInMemory is null || from is null || from < oldestInMemory))
        {
            var olderTo = oldestInMemory is { } oldest && (to is null || to >= oldest) ? oldest.AddTicks(-1) : to;
            var older = await _store.GetAsync(twinId, parameterId, from, olderTo, cancellationToken);
            samples = older.Concat(samples).ToList();
        }

        return new HistoryResponse(twinId, parameterId, dimension, samples.Select(TwinMapper.ToSample).ToList());
    }

    public async Task<ValueAtResponse> GetValueAtAsync(string twinId, string parameterId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var (value, oldestInMemory, interpolation, dimension) = Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            var history = parameter.Temporal.History;
            return (parameter.ValueAt(at), history.Count > 0 ? history[0].Timestamp : (DateTimeOffset?)null,
                parameter.Interpolation, parameter.Core.Dimension);
        });

        // Момент раньше окна в памяти: соседние значения берутся из файлов истории.
        if (_historyStored && oldestInMemory is { } oldest && at < oldest)
        {
            var (before, after) = await _store.GetNeighborsAsync(twinId, parameterId, at, cancellationToken);
            var points = new[] { before, after }.OfType<ParameterSample>().ToList();
            value = ParameterTemporal.Interpolate(points, at, interpolation);
        }

        return new ValueAtResponse(twinId, parameterId, at, value, dimension);
    }

    public ParameterResponse SetExpertValue(string twinId, string parameterId, double? value) =>
        ChangeSettings(twinId, parameterId, settings => settings with { ExpertValue = value });

    public ParameterResponse SetCriterion(string twinId, string parameterId, double warning, double critical, ThresholdDirection direction) =>
        ChangeSettings(twinId, parameterId,
            settings => settings with { Criterion = new QualityCriterion(parameterId, warning, critical, direction) });

    public ParameterResponse RemoveCriterion(string twinId, string parameterId) =>
        ChangeSettings(twinId, parameterId, settings => settings with { Criterion = null });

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

    /// <summary>Загружает сохранённую историю в параметр, у которого ещё нет значений.</summary>
    public void RestoreHistory(string twinId, string parameterId, IReadOnlyList<ParameterSample> history) =>
        Use(twinId, model =>
        {
            model.Parametric.RestoreHistory(parameterId, history);
            return history.Count;
        });

    /// <summary>Удаляет из памяти историю старше <paramref name="cutoff"/> у всех двойников.</summary>
    /// <returns>Количество удалённых значений.</returns>
    public int TrimHistory(DateTimeOffset cutoff) =>
        _repository.GetAll().Sum(model => Locked(model, m => m.Parametric.TrimHistory(cutoff)));

    /// <summary>
    /// Меняет ve или критерий параметра и сохраняет новые настройки в JSON. Если сохранить
    /// не удалось, модель возвращается к прежним настройкам: состояние в памяти и в файле совпадает.
    /// </summary>
    private ParameterResponse ChangeSettings(string twinId, string parameterId, Func<ParameterSettings, ParameterSettings> change) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            var previous = model.GetSettings(parameterId);
            var updated = previous;
            Validate(() =>
            {
                updated = change(previous);
                model.ApplySettings(parameterId, updated);
            });

            if (updated != previous)
            {
                try
                {
                    _settings.Save(model.Id, parameterId, updated);
                }
                catch
                {
                    model.ApplySettings(parameterId, previous);
                    throw;
                }
            }

            return TwinMapper.ToParameter(model, parameter);
        });

    private T Use<T>(string twinId, Func<ComplexModel, T> action)
    {
        var model = _repository.Find(twinId) ?? throw new TwinNotFoundException($"Двойник «{twinId}» не найден.");
        return Locked(model, action);
    }

    /// <summary>
    /// Одна блокировка на всю иерархию: измерение подсистемы пересчитывает параметры родителя,
    /// а оценка родителя читает состояние подсистем.
    /// </summary>
    private T Locked<T>(ComplexModel model, Func<ComplexModel, T> action)
    {
        lock (_locks.GetOrAdd(model.Parametric.Root.Id, _ => new object()))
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
