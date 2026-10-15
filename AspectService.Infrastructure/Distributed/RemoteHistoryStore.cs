using System.Globalization;
using System.Net.Http.Json;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Mqtt;
using MQTTnet.Protocol;

namespace AspectService.Infrastructure.Distributed;

/// <summary>Соседние значения истории: последнее не позже момента и первое после него.</summary>
public sealed record HistoryNeighbors(ParameterSample? Before, ParameterSample? After);

/// <summary>
/// История параметров узла двойников в распределённом режиме: зафиксированные значения публикуются
/// в топики <c>{root}/twins/{twinId}/history/{parameterId}</c> с QoS 1, а записывает их архив истории
/// (<see cref="HistoryArchiveService"/>). Читается история по HTTP из того же архива.
/// </summary>
/// <remarks>
/// Запись считается выполненной, когда брокер подтвердил приём; пока архив недоступен, брокер
/// копит сообщения в его постоянной сессии. Без связи с брокером запись завершается ошибкой,
/// и значения остаются в памяти до следующей попытки.
/// </remarks>
public sealed class RemoteHistoryStore : IHistoryStore
{
    private readonly MqttBus _bus;
    private readonly HttpClient _http;
    private readonly string _root;

    /// <param name="http">Клиент с базовым адресом архива истории.</param>
    public RemoteHistoryStore(MqttBus bus, HttpClient http, string topicRoot)
    {
        _bus = bus;
        _http = http;
        _root = topicRoot;
    }

    public async Task AppendAsync(IReadOnlyCollection<HistoryRecord> records, CancellationToken cancellationToken)
    {
        foreach (var record in records)
        {
            var topic = BusTopics.TwinParameter(_root, record.TwinId, BusTopics.History, record.ParameterId);
            var payload = new ReadingPayload(record.Sample.Value, record.Sample.Timestamp).ToJson();
            await _bus.PublishAsync(topic, payload, qos: MqttQualityOfServiceLevel.AtLeastOnce, cancellationToken: cancellationToken);
        }
    }

    public async Task<IReadOnlyList<ParameterSample>> GetAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var query = string.Join("&", new[] { ("from", from), ("to", to) }
            .Where(p => p.Item2 is not null)
            .Select(p => $"{p.Item1}={Uri.EscapeDataString(Format(p.Item2!.Value))}"));
        var url = HistoryPath(twinId, parameterId) + (query.Length > 0 ? "?" + query : "");
        return await _http.GetFromJsonAsync<List<ParameterSample>>(url, cancellationToken) ?? [];
    }

    public async Task<(ParameterSample? Before, ParameterSample? After)> GetNeighborsAsync(
        string twinId,
        string parameterId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var url = $"{HistoryPath(twinId, parameterId)}/neighbors?at={Uri.EscapeDataString(Format(at))}";
        var neighbors = await _http.GetFromJsonAsync<HistoryNeighbors>(url, cancellationToken);
        return (neighbors?.Before, neighbors?.After);
    }

    public override string ToString() => $"архив истории {_http.BaseAddress}";

    /// <summary>Путь запроса истории параметра в архиве.</summary>
    public static string HistoryPath(string twinId, string parameterId) =>
        $"internal/history/{Uri.EscapeDataString(twinId)}/{Uri.EscapeDataString(parameterId)}";

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
}
