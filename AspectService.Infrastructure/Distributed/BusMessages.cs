using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Configuration;
using AspectService.Infrastructure.Simulation;

namespace AspectService.Infrastructure.Distributed;

// Сообщения служебных топиков (BusTopics). Значения параметров и зафиксированные значения
// передаются в том же формате, что и измерения устройств: ReadingPayload { value, timestamp }.

/// <summary>Экспертное значение и критерий оценки параметра - те же поля, что в описании двойника.</summary>
public sealed record SettingsMessage(double? Expert, CriterionMessage? Quality)
{
    public static SettingsMessage From(ParameterSettings settings) =>
        new(settings.ExpertValue, settings.Criterion is { } c ? new CriterionMessage(c.Warning, c.Critical, c.Direction) : null);

    /// <exception cref="ArgumentException">Пороги критерия некорректны.</exception>
    public ParameterSettings ToSettings(string parameterId) =>
        new(Expert, Quality is { } q ? new QualityCriterion(parameterId, q.Warning, q.Critical, q.Direction) : null);
}

public sealed record CriterionMessage(double Warning, double Critical, ThresholdDirection Direction);

/// <summary>
/// Привязка параметра к точке данных устройства - строка таблицы привязок (<see cref="Sources.SourceRegistry"/>),
/// которую узел двойников передаёт шлюзу сбора. <c>Source = null</c> - привязка снята.
/// </summary>
public sealed record SourceMessage(string AspectId, SourceDocument? Source);

/// <summary>Общая оценка двойника.</summary>
public sealed record QualityMessage(QualityStatus Status, DateTimeOffset Timestamp);

/// <summary>
/// Узел распределённой системы. Публикуется при подключении к брокеру и при изменении состава;
/// при обрыве связи брокер сам публикует то же сообщение с <c>Online = false</c> (LWT).
/// </summary>
/// <param name="Url">Адрес REST API узла двойников.</param>
public sealed record NodeAnnouncement(
    string NodeId,
    NodeRole Role,
    bool Online,
    string? Url,
    IReadOnlyList<TwinAnnouncement> Twins,
    IReadOnlyList<SimulatorAnnouncement> Simulators);

/// <summary>Двойник, которого ведёт узел, и его подсистемы.</summary>
public sealed record TwinAnnouncement(string Id, string Name, IReadOnlyList<string> Subsystems);

/// <summary>Симулятор устройства, работающий на узле.</summary>
public sealed record SimulatorAnnouncement(string DeviceId, string Protocol, bool Enabled, PumpMotorFault Fault);

/// <summary>Команда симулятору: внедрить неисправность.</summary>
public sealed record FaultCommand(PumpMotorFault Fault);

/// <summary>Сериализация сообщений шины.</summary>
public static class BusJson
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static bool TryDeserialize<T>(ReadOnlySequence<byte> utf8, [NotNullWhen(true)] out T? value) where T : class
    {
        value = null;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            value = JsonSerializer.Deserialize<T>(ref reader, Json);
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
