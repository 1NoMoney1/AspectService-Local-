using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Persistence;

/// <summary>
/// Параметры, добавленные к двойнику через REST API. Хранятся в формате описания двойника
/// и добавляются к модели при запуске.
/// </summary>
public interface IAddedParameterStore
{
    /// <summary>Параметры, добавленные к двойнику, в порядке добавления.</summary>
    IReadOnlyList<ParameterDefinition> LoadAdded(string twinId);

    /// <summary>Сохраняет добавленный параметр.</summary>
    void SaveAdded(string twinId, ParameterDefinition definition);

    /// <summary>Удаляет добавленный параметр вместе с его сохранёнными настройками и привязкой.</summary>
    void RemoveAdded(string twinId, string parameterId);
}

/// <summary>
/// Изменения двойника, сделанные через API, в JSON-файлах: по файлу на двойник, <c>{каталог}/{twinId}.json</c>.
/// Поля те же, что у параметра в описании двойника:
/// <code>
/// {
///   "twinId": "pump-02",
///   "parameters": {
///     "voltage": { "expert": 390, "quality": { "warning": 5, "critical": 10, "direction": "both" } },
///     "current": { "expert": 22, "quality": null }
///   },
///   "sources": {
///     "speed": { "protocol": "modbus", "address": "8", "device": "pump-02", "access": "read" },
///     "vibration": null
///   },
///   "added": [
///     { "aspectId": "thermal", "parameter": { "id": "bearing_temperature", "min": -40, "max": 150, ... } }
///   ]
/// }
/// </code>
/// В <c>parameters</c> попадают только параметры с изменёнными ve или критерием, и для них записываются оба поля:
/// <c>null</c> означает, что значение сброшено (ve не задано или критерий удалён). В <c>sources</c> - изменённые
/// привязки к точкам данных устройств (<c>null</c> - привязка снята), в <c>added</c> - параметры, добавленные через API.
/// </summary>
/// <remarks>
/// Файл перезаписывается целиком через временный файл и переименование, поэтому
/// при сбое остаётся либо прежняя, либо новая версия, но не обрезанный JSON.
/// </remarks>
public sealed class JsonTwinSettingsStore : ITwinSettingsStore, IAddedParameterStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, TwinFile> _cache = new();

    public JsonTwinSettingsStore(IOptions<TwinsOptions> options, IHostEnvironment environment)
        : this(Path.Combine(environment.ContentRootPath, options.Value.SettingsDirectory))
    {
    }

    public JsonTwinSettingsStore(string directory)
    {
        RootDirectory = Path.GetFullPath(directory);
    }

    public string RootDirectory { get; }

    public string FilePath(string twinId)
    {
        if (string.IsNullOrWhiteSpace(twinId) || twinId is "." or ".." || twinId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || twinId.Contains('/') || twinId.Contains('\\'))
            throw new ArgumentException($"Идентификатор «{twinId}» нельзя использовать как имя файла настроек.", nameof(twinId));
        return Path.Combine(RootDirectory, twinId + ".json");
    }

    /// <exception cref="TwinConfigurationException">Файл настроек повреждён.</exception>
    public IReadOnlyDictionary<string, ParameterSettings> Load(string twinId)
    {
        lock (_gate)
            return new Dictionary<string, ParameterSettings>(Cached(twinId).Parameters);
    }

    public void Save(string twinId, string parameterId, ParameterSettings settings) =>
        Update(twinId, file => file with { Parameters = new Dictionary<string, ParameterSettings>(file.Parameters) { [parameterId] = settings } });

    /// <exception cref="TwinConfigurationException">Файл настроек повреждён.</exception>
    public IReadOnlyDictionary<string, DataSource?> LoadSources(string twinId)
    {
        lock (_gate)
            return new Dictionary<string, DataSource?>(Cached(twinId).Sources);
    }

    public void SaveSource(string twinId, string parameterId, DataSource? source) =>
        Update(twinId, file => file with { Sources = new Dictionary<string, DataSource?>(file.Sources) { [parameterId] = source } });

    /// <exception cref="TwinConfigurationException">Файл настроек повреждён.</exception>
    public IReadOnlyList<ParameterDefinition> LoadAdded(string twinId)
    {
        lock (_gate)
            return Cached(twinId).Added.ToList();
    }

    public void SaveAdded(string twinId, ParameterDefinition definition) =>
        Update(twinId, file => file with
        {
            Added = file.Added.Where(d => d.Parameter.Id != definition.Parameter.Id).Append(definition).ToList(),
        });

    public void RemoveAdded(string twinId, string parameterId) =>
        Update(twinId, file =>
        {
            var parameters = new Dictionary<string, ParameterSettings>(file.Parameters);
            var sources = new Dictionary<string, DataSource?>(file.Sources);
            parameters.Remove(parameterId);
            sources.Remove(parameterId);
            return new TwinFile(parameters, sources, file.Added.Where(d => d.Parameter.Id != parameterId).ToList());
        });

    private void Update(string twinId, Func<TwinFile, TwinFile> change)
    {
        lock (_gate)
        {
            var updated = change(Cached(twinId));
            Write(twinId, updated);
            _cache[twinId] = updated;
        }
    }

    private TwinFile Cached(string twinId)
    {
        if (!_cache.TryGetValue(twinId, out var file))
        {
            file = Read(twinId);
            _cache[twinId] = file;
        }

        return file;
    }

    private TwinFile Read(string twinId)
    {
        var path = FilePath(twinId);
        if (!File.Exists(path))
            return TwinFile.Empty;

        SettingsDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<SettingsDocument>(File.ReadAllText(path), Json);
        }
        catch (JsonException ex)
        {
            throw new TwinConfigurationException($"{path}: некорректный JSON настроек двойника: {ex.Message}", ex);
        }

        if (document?.TwinId is { } id && id != twinId)
            throw new TwinConfigurationException($"{path}: файл содержит настройки двойника «{id}», а не «{twinId}».");

        var parameters = new Dictionary<string, ParameterSettings>();
        foreach (var (parameterId, parameter) in document?.Parameters ?? [])
        {
            try
            {
                var criterion = parameter.Quality is { } quality
                    ? new QualityCriterion(
                        parameterId,
                        quality.Warning ?? throw new ArgumentException("не задан порог warning"),
                        quality.Critical ?? throw new ArgumentException("не задан порог critical"),
                        quality.Direction)
                    : null;
                parameters[parameterId] = new ParameterSettings(parameter.Expert, criterion);
            }
            catch (ArgumentException ex)
            {
                throw new TwinConfigurationException($"{path}: параметр «{parameterId}»: {ex.Message.Split('\n')[0]}", ex);
            }
        }

        var sources = new Dictionary<string, DataSource?>();
        foreach (var (parameterId, source) in document?.Sources ?? [])
        {
            try
            {
                sources[parameterId] = source?.ToSource();
            }
            catch (ArgumentException ex)
            {
                throw new TwinConfigurationException($"{path}: привязка параметра «{parameterId}»: {ex.Message.Split('\n')[0]}", ex);
            }
        }

        var added = new List<ParameterDefinition>();
        foreach (var definition in document?.Added ?? [])
        {
            if (string.IsNullOrWhiteSpace(definition.AspectId) || definition.Parameter is null || string.IsNullOrWhiteSpace(definition.Parameter.Id))
                throw new TwinConfigurationException($"{path}: у добавленного параметра не задан aspectId, parameter или parameter.id.");
            added.Add(new ParameterDefinition(definition.AspectId, definition.Parameter));
        }

        return new TwinFile(parameters, sources, added);
    }

    private void Write(string twinId, TwinFile file)
    {
        var document = new SettingsDocument
        {
            TwinId = twinId,
            Parameters = file.Parameters
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ToDictionary(p => p.Key, p => new ParameterSettingsDocument
                {
                    Expert = p.Value.ExpertValue,
                    Quality = p.Value.Criterion is { } c
                        ? new QualityDocument { Warning = c.Warning, Critical = c.Critical, Direction = c.Direction }
                        : null,
                }),
            Sources = file.Sources.Count == 0
                ? null
                : file.Sources
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .ToDictionary(p => p.Key, p => p.Value is { } source ? SourceDocument.From(source) : null),
            Added = file.Added.Count == 0
                ? null
                : file.Added.Select(d => new AddedParameterDocument { AspectId = d.AspectId, Parameter = d.Parameter }).ToList(),
        };

        var path = FilePath(twinId);
        Directory.CreateDirectory(RootDirectory);
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(document, Json) + "\n", new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            // После успешного переименования временного файла уже нет; после ошибки он удаляется.
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>Содержимое файла двойника.</summary>
    private sealed record TwinFile(
        IReadOnlyDictionary<string, ParameterSettings> Parameters,
        IReadOnlyDictionary<string, DataSource?> Sources,
        IReadOnlyList<ParameterDefinition> Added)
    {
        public static TwinFile Empty { get; } = new(
            new Dictionary<string, ParameterSettings>(), new Dictionary<string, DataSource?>(), []);
    }

    private sealed class SettingsDocument
    {
        public string? TwinId { get; set; }

        public Dictionary<string, ParameterSettingsDocument>? Parameters { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, SourceDocument?>? Sources { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AddedParameterDocument>? Added { get; set; }
    }

    private sealed class ParameterSettingsDocument
    {
        // Оба поля записываются всегда, даже если равны null: null означает сброс.
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Expert { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public QualityDocument? Quality { get; set; }
    }

    private sealed class AddedParameterDocument
    {
        public string? AspectId { get; set; }

        public ParameterDocument? Parameter { get; set; }
    }
}
