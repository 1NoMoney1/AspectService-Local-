using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using AspectService.API.Contracts;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Distributed;
using AspectService.Infrastructure.Persistence;
using AspectService.Infrastructure.Sources;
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

/// <summary>Текущее значение и настройки параметра - то, что узел публикует о своём двойнике.</summary>
public sealed record ParameterState(string ParameterId, ParameterSample? Current, ParameterSettings Settings);

/// <summary>
/// Единая точка доступа к двойникам для API и приёма измерений. Модели не потокобезопасны,
/// поэтому любое обращение к модели выполняется под её блокировкой, а наружу отдаются
/// только неизменяемые ответы.
/// </summary>
/// <remarks>
/// В памяти хранится только недавняя история (<see cref="HistoryOptions.MemoryRetention"/>);
/// запросы за более ранний период дополняются значениями из <see cref="IHistoryStore"/>.
/// Изменённые через API экспертные значения, критерии и привязки к точкам данных сохраняются
/// в <see cref="ITwinSettingsStore"/>, добавленные параметры - в <see cref="IAddedParameterStore"/>.
/// <para>
/// Связь с устройствами двусторонняя: измерения приходят через <see cref="Apply"/>, а команды уходят
/// через <see cref="SendCommandAsync"/> тем же адаптером протокола, который обслуживает точку данных.
/// </para>
/// <para>
/// На узле распределённой системы API и измерения устройств касаются только своих двойников
/// (<see cref="TwinOwnership"/>); реплики подсистем меняются только сообщениями от их узлов
/// (<see cref="ApplyReplica"/>, <see cref="ApplyReplicaSettings"/>).
/// </para>
/// </remarks>
public sealed partial class TwinService : ITwinService
{
    private readonly ITwinRepository _repository;
    private readonly IHistoryStore _store;
    private readonly ITwinSettingsStore _settings;
    private readonly IAddedParameterStore _added;
    private readonly SourceRegistry _sources;
    private readonly IReadOnlyList<IDeviceAdapter> _adapters;
    private readonly TwinOwnership _ownership;
    private readonly TimeProvider _timeProvider;
    private readonly bool _historyStored;
    private readonly ConcurrentDictionary<string, object> _locks = new();

    public TwinService(
        ITwinRepository repository,
        IHistoryStore store,
        ITwinSettingsStore settings,
        IAddedParameterStore added,
        SourceRegistry sources,
        IEnumerable<IDeviceAdapter> adapters,
        TwinOwnership ownership,
        TimeProvider timeProvider,
        IOptions<HistoryOptions> history)
    {
        _repository = repository;
        _store = store;
        _settings = settings;
        _added = added;
        _sources = sources;
        _adapters = adapters.ToList();
        _ownership = ownership;
        _timeProvider = timeProvider;
        _historyStored = history.Value.Enabled;
    }

    /// <summary>
    /// Настройки параметра изменены через API и сохранены: идентификаторы двойника и параметра, новые настройки.
    /// Вызывается под блокировкой модели, поэтому обработчик должен быть быстрым.
    /// </summary>
    public event Action<string, string, ParameterSettings>? SettingsChanged;

    /// <summary>
    /// Двойники, которые ведёт процесс. Состояние и структура модели (параметры, добавленные через API)
    /// читаются и меняются только через методы сервиса, под блокировкой.
    /// </summary>
    public IReadOnlyList<ComplexModel> OwnedModels => _repository.GetAll().Where(m => _ownership.Owns(m.Id)).ToList();

    /// <summary>Реплики подсистем, которые ведут другие узлы.</summary>
    public IReadOnlyList<string> ReplicaIds => _repository.GetAll().Where(m => !_ownership.Owns(m.Id)).Select(m => m.Id).ToList();

    public IReadOnlyList<TwinSummaryResponse> GetTwins() =>
        OwnedModels.Select(model => Locked(model, TwinMapper.ToSummary)).ToList();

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

    /// <summary>
    /// Добавляет к двойнику параметр, описанный в формате файла описания двойника, и сохраняет его:
    /// параметр восстановится при перезапуске. Если параметр привязан к точке данных, адаптер протокола
    /// начинает её опрос без перезапуска.
    /// </summary>
    public ParameterResponse AddParameter(string twinId, AddParameterRequest request) =>
        Use(twinId, model =>
        {
            var definition = new ParameterDefinition(request.AspectId!, request.Parameter!);
            Parameter parameter = null!;
            Validate(() => parameter = TwinDocumentLoader.AddParameter(model, definition));

            try
            {
                _added.SaveAdded(model.Id, definition);
            }
            catch
            {
                model.RemoveParameter(parameter.Id);
                throw;
            }

            if (SourceRegistry.Of(model, parameter) is { } binding)
                _sources.Set(binding);
            return TwinMapper.ToParameter(model, parameter);
        });

    /// <summary>
    /// Удаляет параметр, добавленный через API, вместе с его настройками и привязкой. Параметры из описания
    /// двойника и параметры, от которых зависят формулы Eval, не удаляются.
    /// </summary>
    public void RemoveParameter(string twinId, string parameterId) =>
        Use(twinId, model =>
        {
            FindParameter(model, parameterId);
            var definition = _added.LoadAdded(model.Id).FirstOrDefault(d => d.Parameter.Id == parameterId)
                ?? throw new TwinValidationException(
                    $"Параметр «{parameterId}» задан описанием двойника: удалить можно только параметр, добавленный через API.");

            Validate(() => model.RemoveParameter(parameterId));
            try
            {
                _added.RemoveAdded(model.Id, parameterId);
            }
            catch
            {
                TwinDocumentLoader.AddParameter(model, definition);
                throw;
            }

            _sources.Remove(model.Id, parameterId);
            return parameterId;
        });

    /// <summary>
    /// Привязывает первичный параметр к точке данных устройства (тегу) или снимает привязку (<paramref name="request"/> = null).
    /// Привязка сохраняется в JSON; адаптер протокола перестраивает опрос или подписки без перезапуска.
    /// </summary>
    public ParameterResponse SetSource(string twinId, string parameterId, SourceRequest? request) =>
        Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            if (parameter.Kind != ParameterKind.Primary)
                throw new TwinValidationException(
                    $"Параметр «{parameterId}» вторичный: его значение вычисляет оператор Eval, к устройству он не привязывается.");

            DataSource? source = null;
            if (request is not null)
                Validate(() =>
                {
                    source = new DataSource(request.Protocol!, request.Address!, request.Device, request.Access);
                    SourceProtocols.Validate(source);
                });

            var previous = parameter.Source;
            if (previous != source)
            {
                model.Parametric.SetSource(parameterId, source);
                try
                {
                    _settings.SaveSource(model.Id, parameterId, source);
                }
                catch
                {
                    model.Parametric.SetSource(parameterId, previous);
                    throw;
                }

                if (SourceRegistry.Of(model, parameter) is { } binding)
                    _sources.Set(binding);
                else
                    _sources.Remove(model.Id, parameterId);
            }

            return TwinMapper.ToParameter(model, parameter);
        });

    /// <summary>
    /// Передаёт устройству новое значение параметра (уставку): обратная информационная связь модель → объект.
    /// Значение проверяется по области определения и уходит в точку данных параметра через адаптер её протокола.
    /// Новое значение vm придёт от устройства обычным измерением - так двойник видит, что команда выполнена.
    /// </summary>
    public async Task<CommandResponse> SendCommandAsync(string twinId, string parameterId, double value, CancellationToken cancellationToken)
    {
        var command = Use(twinId, model =>
        {
            var parameter = FindParameter(model, parameterId);
            if (parameter.Kind != ParameterKind.Primary)
                throw new TwinValidationException(
                    $"Параметр «{parameterId}» вторичный: его значение вычисляет оператор Eval, устройству его не передать.");
            if (parameter.Source is not { } source)
                throw new TwinValidationException($"Параметр «{parameterId}» не привязан к точке данных устройства.");
            if (!source.Writable)
                throw new TwinValidationException(
                    $"Точка данных параметра «{parameterId}» ({source}) только для чтения: для команд в привязке нужен доступ ReadWrite.");
            if (!parameter.Core.Conforms(value) || !parameter.Core.IsInDomain(value))
                throw new TwinValidationException(string.Format(CultureInfo.InvariantCulture,
                    "Значение {0} не подходит параметру «{1}»: нужно значение типа {2} в области определения [{3}; {4}].",
                    value, parameterId, parameter.Core.Type, parameter.Core.Min, parameter.Core.Max));

            var aspect = model.Parametric.Aspects.First(a => a.Parameters.Contains(parameter));
            return new DeviceCommand(model.Id, aspect.Id, parameterId, source, value);
        });

        var adapter = _adapters.FirstOrDefault(a => a.Serves(command.Source))
            ?? throw new TwinUnavailableException($"Нет драйвера протокола «{command.Source.Protocol}»: команду передать некому.");
        try
        {
            await adapter.WriteAsync(command, cancellationToken);
        }
        catch (DeviceCommandException ex)
        {
            throw new TwinUnavailableException(ex.Message, ex);
        }

        return new CommandResponse(command.TwinId, command.ParameterId, command.Value, SourceResponse.From(command.Source), _timeProvider.GetUtcNow());
    }

    /// <summary>Применяет измерение от устройства к двойнику, которому оно адресовано привязкой.</summary>
    public IngestionOutcome Apply(DeviceReading reading)
    {
        if (_repository.Find(reading.DeviceId) is not { } model || !_ownership.Owns(model.Id))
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

    /// <summary>
    /// Применяет к реплике значение параметра, полученное от узла-владельца: измеренное или вычисленное им.
    /// Изменение реплики пересчитывает Eval её надсистемы на этом узле.
    /// </summary>
    public IngestionOutcome ApplyReplica(string twinId, string parameterId, double value, DateTimeOffset timestamp)
    {
        if (_ownership.Owns(twinId) || _repository.Find(twinId) is not { } model)
            return IngestionOutcome.UnknownTwin;

        return Locked(model, m =>
        {
            if (!m.Parametric.TryGetParameter(parameterId, out _))
                return IngestionOutcome.UnknownParameter;

            try
            {
                return m.Parametric.ApplyReading(parameterId, value, timestamp) ? IngestionOutcome.Applied : IngestionOutcome.Stale;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return IngestionOutcome.InvalidValue;
            }
        });
    }

    /// <summary>Применяет к реплике ve и критерий параметра, заданные на узле-владельце.</summary>
    /// <returns><c>false</c>, если реплики или параметра нет либо настройки не подходят к модели.</returns>
    public bool ApplyReplicaSettings(string twinId, string parameterId, ParameterSettings settings)
    {
        if (_ownership.Owns(twinId) || _repository.Find(twinId) is not { } model)
            return false;

        return Locked(model, m =>
        {
            try
            {
                m.ApplySettings(parameterId, settings);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
            {
                return false;
            }
        });
    }

    /// <summary>Текущие значения и настройки всех параметров своего двойника.</summary>
    public IReadOnlyList<ParameterState> GetState(string twinId) =>
        Use(twinId, model => model.Parametric.Parameters
            .Select(p => new ParameterState(p.Id, p.Temporal.Current, model.GetSettings(p.Id)))
            .ToList());

    /// <summary>Общая оценка своего двойника.</summary>
    public QualityStatus GetStatus(string twinId) => Use(twinId, model => model.Evaluate().Status);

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

                SettingsChanged?.Invoke(model.Id, parameterId, updated);
            }

            return TwinMapper.ToParameter(model, parameter);
        });

    private T Use<T>(string twinId, Func<ComplexModel, T> action)
    {
        // Реплики подсистем видны только этому узлу: через API к ним не обращаются.
        if (_repository.Find(twinId) is not { } model || !_ownership.Owns(model.Id))
            throw new TwinNotFoundException($"Двойник «{twinId}» не найден.");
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
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TwinConfigurationException)
        {
            // Сообщение ArgumentException содержит служебный хвост «(Parameter 'x')» и строку
            // с фактическим значением; клиенту нужна только первая часть.
            var firstLine = ex.Message.Split('\n')[0].TrimEnd('\r');
            throw new TwinValidationException(ParameterSuffix().Replace(firstLine, ""));
        }
    }

    Task<IReadOnlyList<TwinSummaryResponse>> ITwinService.GetTwinsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(GetTwins());

    Task<TwinResponse> ITwinService.GetTwinAsync(string twinId, CancellationToken cancellationToken) =>
        Task.FromResult(GetTwin(twinId));

    Task<TwinQualityResponse> ITwinService.GetQualityAsync(string twinId, CancellationToken cancellationToken) =>
        Task.FromResult(GetQuality(twinId));

    Task<ParameterResponse> ITwinService.GetParameterAsync(string twinId, string parameterId, CancellationToken cancellationToken) =>
        Task.FromResult(GetParameter(twinId, parameterId));

    Task<ParameterResponse> ITwinService.SetExpertValueAsync(string twinId, string parameterId, double? value, CancellationToken cancellationToken) =>
        Task.FromResult(SetExpertValue(twinId, parameterId, value));

    Task<ParameterResponse> ITwinService.SetCriterionAsync(
        string twinId,
        string parameterId,
        double warning,
        double critical,
        ThresholdDirection direction,
        CancellationToken cancellationToken) =>
        Task.FromResult(SetCriterion(twinId, parameterId, warning, critical, direction));

    Task<ParameterResponse> ITwinService.RemoveCriterionAsync(string twinId, string parameterId, CancellationToken cancellationToken) =>
        Task.FromResult(RemoveCriterion(twinId, parameterId));

    Task<ParameterResponse> ITwinService.AddParameterAsync(string twinId, AddParameterRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(AddParameter(twinId, request));

    Task ITwinService.RemoveParameterAsync(string twinId, string parameterId, CancellationToken cancellationToken)
    {
        RemoveParameter(twinId, parameterId);
        return Task.CompletedTask;
    }

    Task<ParameterResponse> ITwinService.SetSourceAsync(string twinId, string parameterId, SourceRequest? request, CancellationToken cancellationToken) =>
        Task.FromResult(SetSource(twinId, parameterId, request));

    [GeneratedRegex(@"\s*\(Parameter '[^']*'\)$")]
    private static partial Regex ParameterSuffix();
}
