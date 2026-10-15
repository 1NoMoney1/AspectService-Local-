using System.Globalization;
using System.Text;
using System.Text.Json;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Persistence;

/// <summary>
/// История параметров в файлах JSON Lines: по файлу на параметр и сутки (UTC),
/// <c>{каталог}/{twinId}/{parameterId}/{гггг-ММ-дд}.jsonl</c>. Каждая строка - отдельный JSON-объект
/// в том же формате, что и сообщение MQTT: <c>{"timestamp":"2026-09-30T12:00:00.1234567Z","value":22.4}</c>.
/// </summary>
/// <remarks>
/// Новые значения только дописываются в конец файла, поэтому запись не зависит от размера истории.
/// Время хранится с точностью до тика. Строка, оборванная при аварийном завершении, при чтении
/// пропускается, а следующая запись начинается с новой строки. Каталоги создаются при первой записи.
/// </remarks>
public sealed class JsonHistoryStore : IHistoryStore
{
    private const string Extension = ".jsonl";
    private const string DateFormat = "yyyy-MM-dd";
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // Запись и чтение одного экземпляра не пересекаются: читатель не увидит недописанную строку.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonHistoryStore(IOptions<HistoryOptions> options, IHostEnvironment environment)
        : this(Path.Combine(environment.ContentRootPath, options.Value.Directory))
    {
    }

    public JsonHistoryStore(string directory)
    {
        RootDirectory = Path.GetFullPath(directory);
    }

    /// <summary>Корневой каталог истории.</summary>
    public string RootDirectory { get; }

    public override string ToString() => RootDirectory;

    /// <summary>Строк, пропущенных при чтении как повреждённые (с момента создания экземпляра).</summary>
    public int SkippedLines { get; private set; }

    /// <summary>Файл истории параметра за сутки, в которые попадает <paramref name="timestamp"/>.</summary>
    public string FilePath(string twinId, string parameterId, DateTimeOffset timestamp) =>
        Path.Combine(ParameterDirectory(twinId, parameterId), timestamp.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture) + Extension);

    public async Task AppendAsync(IReadOnlyCollection<HistoryRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return;

        // Порядок значений внутри файла сохраняется: группировка устойчива.
        var files = records.GroupBy(r => FilePath(r.TwinId, r.ParameterId, r.Sample.Timestamp));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var file in files)
                await AppendFileAsync(file.Key, file.Select(r => r.Sample), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ParameterSample>> GetAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var fromDate = from is { } f ? DateOnly.FromDateTime(f.UtcDateTime) : DateOnly.MinValue;
        var toDate = to is { } t ? DateOnly.FromDateTime(t.UtcDateTime) : DateOnly.MaxValue;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var samples = new List<ParameterSample>();
            foreach (var (date, path) in DayFiles(twinId, parameterId))
            {
                if (date < fromDate || date > toDate)
                    continue;
                samples.AddRange((await ReadFileAsync(path, cancellationToken))
                    .Where(s => (from is null || s.Timestamp >= from) && (to is null || s.Timestamp <= to)));
            }

            // Сортировка устойчива: значения с одинаковым временем остаются в порядке записи.
            return samples.OrderBy(s => s.Timestamp).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(ParameterSample? Before, ParameterSample? After)> GetNeighborsAsync(
        string twinId,
        string parameterId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var date = DateOnly.FromDateTime(at.UtcDateTime);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var files = DayFiles(twinId, parameterId);
            ParameterSample? before = null, after = null;

            // Файлы просматриваются от суток момента at в обе стороны до первого найденного значения.
            // При одинаковом времени «до» - последнее записанное значение, «после» - первое.
            foreach (var (_, path) in files.Where(f => f.Date <= date).Reverse())
            {
                before = Ordered(await ReadFileAsync(path, cancellationToken)).LastOrDefault(s => s!.Value.Timestamp <= at);
                if (before is not null)
                    break;
            }

            foreach (var (_, path) in files.Where(f => f.Date >= date))
            {
                after = Ordered(await ReadFileAsync(path, cancellationToken)).FirstOrDefault(s => s!.Value.Timestamp > at);
                if (after is not null)
                    break;
            }

            return (before, after);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IEnumerable<ParameterSample?> Ordered(IEnumerable<ParameterSample> samples) =>
        samples.OrderBy(s => s.Timestamp).Select(s => (ParameterSample?)s);

    private string ParameterDirectory(string twinId, string parameterId) =>
        Path.Combine(RootDirectory, SafeName(twinId, nameof(twinId)), SafeName(parameterId, nameof(parameterId)));

    /// <summary>Файлы истории параметра в порядке дат.</summary>
    private List<(DateOnly Date, string Path)> DayFiles(string twinId, string parameterId)
    {
        var directory = ParameterDirectory(twinId, parameterId);
        if (!Directory.Exists(directory))
            return [];

        var files = new List<(DateOnly, string)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*" + Extension))
        {
            // Посторонние файлы в каталоге истории не мешают чтению.
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                files.Add((date, path));
        }

        return files.OrderBy(f => f.Item1).ToList();
    }

    private static async Task AppendFileAsync(string path, IEnumerable<ParameterSample> samples, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        await using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);

        // Если предыдущая запись оборвалась посреди строки, новые значения начинаются с новой строки.
        var text = new StringBuilder();
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
                text.Append('\n');
        }

        stream.Seek(0, SeekOrigin.End);
        foreach (var sample in samples)
            text.Append(Serialize(sample)).Append('\n');

        await stream.WriteAsync(Utf8.GetBytes(text.ToString()), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private async Task<List<ParameterSample>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var samples = new List<ParameterSample>();
        foreach (var line in await File.ReadAllLinesAsync(path, Utf8, cancellationToken))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (TryDeserialize(line, out var sample))
                samples.Add(sample);
            else
                SkippedLines++;
        }

        return samples;
    }

    private static string Serialize(ParameterSample sample)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("timestamp", sample.Timestamp.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
            writer.WriteNumber("value", sample.Value);
            writer.WriteEndObject();
        }

        return Utf8.GetString(buffer.ToArray());
    }

    private static bool TryDeserialize(string line, out ParameterSample sample)
    {
        sample = default;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("timestamp", out var timestamp)
                || !root.TryGetProperty("value", out var value)
                || timestamp.ValueKind != JsonValueKind.String
                || !value.TryGetDouble(out var number)
                || !DateTimeOffset.TryParse(timestamp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time))
                return false;

            sample = new ParameterSample(time, number);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Идентификатор используется как имя каталога, поэтому не должен выходить за пределы хранилища.</summary>
    private static string SafeName(string id, string argument)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains('/') || id.Contains('\\'))
            throw new ArgumentException($"Идентификатор «{id}» нельзя использовать как имя каталога истории.", argument);
        return id;
    }
}
