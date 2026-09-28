using System.Text.Json;
using System.Text.Json.Serialization;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Infrastructure.Configuration;

/// <summary>
/// Загружает комплексную модель двойника из JSON-описания.
/// </summary>
public static class TwinDocumentLoader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Загружает все файлы <c>*.json</c> из каталога. Подсистемы (поле <c>subsystems</c>)
    /// могут быть описаны в других файлах этого каталога; они строятся раньше родителей.
    /// </summary>
    public static IReadOnlyList<ComplexModel> LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            throw new TwinConfigurationException($"Каталог с описаниями двойников не найден: {directory}");

        var sources = Directory.GetFiles(directory, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => (Source: Path.GetFileName(path), Json: File.ReadAllText(path)));
        return LoadAll(sources);
    }

    /// <summary>Загружает набор описаний, между которыми могут быть ссылки на подсистемы.</summary>
    /// <param name="sources">Имя источника для сообщений об ошибках и JSON-описание.</param>
    public static IReadOnlyList<ComplexModel> LoadAll(IEnumerable<(string Source, string Json)> sources)
    {
        var documents = new Dictionary<string, (TwinDocument Document, string Source)>();
        foreach (var (source, json) in sources)
        {
            var document = Parse(json, source);
            var id = Required(document.Id, "id", source);
            if (!documents.TryAdd(id, (document, source)))
                throw new TwinConfigurationException($"{source}: двойник «{id}» уже описан в {documents[id].Source}.");
        }

        var built = new Dictionary<string, ComplexModel>();
        var inProgress = new HashSet<string>();

        ComplexModel BuildWithSubsystems(string id)
        {
            if (built.TryGetValue(id, out var ready))
                return ready;

            var (document, source) = documents[id];
            if (!inProgress.Add(id))
                throw new TwinConfigurationException($"{source}: циклическая ссылка на подсистемы через «{id}».");

            var subsystems = new List<ComplexModel>();
            foreach (var subsystemId in document.Subsystems ?? [])
            {
                if (subsystems.Any(s => s.Id == subsystemId))
                    throw new TwinConfigurationException($"{source}: подсистема «{subsystemId}» указана дважды.");
                if (!documents.ContainsKey(subsystemId))
                    throw new TwinConfigurationException($"{source}: подсистема «{subsystemId}» не описана.");
                subsystems.Add(BuildWithSubsystems(subsystemId));
            }

            var model = Build(document, source, subsystems);
            inProgress.Remove(id);
            built.Add(id, model);
            return model;
        }

        foreach (var id in documents.Keys)
            BuildWithSubsystems(id);

        return documents.Keys.Select(id => built[id]).ToList();
    }

    /// <summary>Загружает один двойник без подсистем.</summary>
    public static ComplexModel LoadFile(string path) => Load(File.ReadAllText(path), Path.GetFileName(path));

    /// <summary>Загружает один двойник без подсистем.</summary>
    /// <param name="source">Имя источника для сообщений об ошибках.</param>
    /// <exception cref="TwinConfigurationException">Описание некорректно.</exception>
    public static ComplexModel Load(string json, string source = "описание двойника")
    {
        var document = Parse(json, source);
        if (document.Subsystems is { Count: > 0 })
            throw new TwinConfigurationException($"{source}: двойник с подсистемами загружается вместе с ними (LoadDirectory или LoadAll).");

        return Build(document, source, []);
    }

    private static TwinDocument Parse(string json, string source)
    {
        TwinDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<TwinDocument>(json, Json);
        }
        catch (JsonException ex)
        {
            throw new TwinConfigurationException($"{source}: некорректный JSON: {ex.Message}", ex);
        }

        return document ?? throw new TwinConfigurationException($"{source}: пустое описание.");
    }

    private static ComplexModel Build(TwinDocument document, string source, IReadOnlyList<ComplexModel> subsystems)
    {
        var twin = Wrap(source, () => new TwinObject(Required(document.Id, "id"), document.Name ?? document.Id!));
        foreach (var subsystem in subsystems)
            Wrap(source, () => { twin.AddChild(subsystem.Parametric); return subsystem; });

        var subsystemIds = subsystems.Select(s => s.Id).ToList();
        var criteria = new List<QualityCriterion>();

        foreach (var aspectDocument in document.Aspects ?? [])
        {
            var aspectId = Required(aspectDocument.Id, "id аспекта", source);
            Wrap(source, () => twin.AddAspect(aspectId, aspectDocument.Name ?? aspectId));

            foreach (var parameterDocument in aspectDocument.Parameters ?? [])
            {
                var context = $"{source}: параметр «{parameterDocument.Id}»";
                var parameter = Wrap(context, () => BuildParameter(parameterDocument, subsystemIds));
                Wrap(context, () => twin.AddParameter(aspectId, parameter, parameterDocument.Expert));

                if (parameterDocument.Quality is { } quality)
                    criteria.Add(Wrap(context, () => new QualityCriterion(
                        parameter.Id,
                        Required(quality.Warning, "quality.warning"),
                        Required(quality.Critical, "quality.critical"),
                        quality.Direction)));
            }
        }

        return Wrap(source, () => new ComplexModel(twin, new QualimetricModel(criteria), subsystems));
    }

    private static Parameter BuildParameter(ParameterDocument document, IReadOnlyList<string> subsystemIds)
    {
        var min = Required(document.Min, "min");
        var max = Required(document.Max, "max");
        var init = document.Init ?? (min <= 0 && 0 <= max ? 0 : min);
        var core = new ParameterCore(Required(document.Id, "id"), document.Name ?? document.Id!, document.Type, min, max, init, document.Dimension ?? "");

        IMeasure measure = document.Measure?.ToLowerInvariant() switch
        {
            "absolute" => AbsoluteMeasure.Instance,
            "relative" => RelativeMeasure.Instance,
            null => throw new ArgumentException("не задана мера невязки (measure): absolute или relative."),
            var other => throw new ArgumentException($"неизвестная мера невязки «{other}»: ожидается absolute или relative."),
        };

        var fixationDocument = document.Fixation
            ?? throw new ArgumentException("не задано правило фиксации (fixation): interval и/или deltaMin.");
        var fixation = new FixationPolicy(fixationDocument.Interval, fixationDocument.DeltaMin);

        if (string.IsNullOrWhiteSpace(document.Eval))
            return Parameter.Primary(core, measure, fixation);

        var formula = Formula.Parse(document.Eval);
        if (formula.SubsystemVariables.Count > 0 && subsystemIds.Count == 0)
            throw new ArgumentException("формула использует sub.параметр, но у двойника нет подсистем (subsystems).");

        return Parameter.Secondary(
            core,
            measure,
            fixation,
            new EvalCoupling(formula.Inputs(subsystemIds), values => formula.Evaluate(values, subsystemIds), formula.Text));
    }

    private static T Required<T>(T? value, string name, string? context = null) where T : struct =>
        value ?? throw Missing(name, context);

    private static string Required(string? value, string name, string? context = null) =>
        string.IsNullOrWhiteSpace(value) ? throw Missing(name, context) : value;

    private static Exception Missing(string name, string? context)
    {
        var message = $"не задано поле {name}.";
        return context is null ? new ArgumentException(message) : new TwinConfigurationException($"{context}: {message}");
    }

    /// <summary>Добавляет к ошибкам модели указание, в каком месте описания они возникли.</summary>
    private static T Wrap<T>(string context, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            throw new TwinConfigurationException($"{context}: {ex.Message}", ex);
        }
    }
}
