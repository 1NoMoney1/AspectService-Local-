using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Persistence;

/// <summary>
/// Настройки параметров, изменённые через API, в JSON-файлах: по файлу на двойник,
/// <c>{каталог}/{twinId}.json</c>. Поля те же, что у параметра в описании двойника:
/// <code>
/// {
///   "twinId": "pump-01",
///   "parameters": {
///     "voltage": { "expert": 390, "quality": { "warning": 5, "critical": 10, "direction": "both" } },
///     "current": { "expert": 22, "quality": null }
///   }
/// }
/// </code>
/// В файл попадают только изменённые параметры, и для них записываются оба поля:
/// <c>null</c> означает, что значение сброшено (ve не задано или критерий удалён).
/// </summary>
/// <remarks>
/// Файл перезаписывается целиком через временный файл и переименование, поэтому
/// при сбое остаётся либо прежняя, либо новая версия, но не обрезанный JSON.
/// </remarks>
public sealed class JsonTwinSettingsStore : ITwinSettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, ParameterSettings>> _cache = new();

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
            return new Dictionary<string, ParameterSettings>(Cached(twinId));
    }

    public void Save(string twinId, string parameterId, ParameterSettings settings)
    {
        lock (_gate)
        {
            var updated = new Dictionary<string, ParameterSettings>(Cached(twinId)) { [parameterId] = settings };
            Write(twinId, updated);
            _cache[twinId] = updated;
        }
    }

    private Dictionary<string, ParameterSettings> Cached(string twinId)
    {
        if (!_cache.TryGetValue(twinId, out var settings))
        {
            settings = Read(twinId);
            _cache[twinId] = settings;
        }

        return settings;
    }

    private Dictionary<string, ParameterSettings> Read(string twinId)
    {
        var path = FilePath(twinId);
        if (!File.Exists(path))
            return new Dictionary<string, ParameterSettings>();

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

        var result = new Dictionary<string, ParameterSettings>();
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
                result[parameterId] = new ParameterSettings(parameter.Expert, criterion);
            }
            catch (ArgumentException ex)
            {
                throw new TwinConfigurationException($"{path}: параметр «{parameterId}»: {ex.Message.Split('\n')[0]}", ex);
            }
        }

        return result;
    }

    private void Write(string twinId, Dictionary<string, ParameterSettings> settings)
    {
        var document = new SettingsDocument
        {
            TwinId = twinId,
            Parameters = settings
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ToDictionary(p => p.Key, p => new ParameterSettingsDocument
                {
                    Expert = p.Value.ExpertValue,
                    Quality = p.Value.Criterion is { } c
                        ? new QualityDocument { Warning = c.Warning, Critical = c.Critical, Direction = c.Direction }
                        : null,
                }),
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

    private sealed class SettingsDocument
    {
        public string? TwinId { get; set; }

        public Dictionary<string, ParameterSettingsDocument>? Parameters { get; set; }
    }

    private sealed class ParameterSettingsDocument
    {
        // Оба поля записываются всегда, даже если равны null: null означает сброс.
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Expert { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public QualityDocument? Quality { get; set; }
    }
}
