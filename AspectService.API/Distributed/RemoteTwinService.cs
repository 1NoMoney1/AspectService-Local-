using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AspectService.API.Contracts;
using AspectService.API.Services;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Distributed;

namespace AspectService.API.Distributed;

/// <summary>
/// Двойники в API-шлюзе: запрос передаётся по HTTP узлу, который ведёт двойник (<see cref="NodeDirectory"/>),
/// а ответ узла возвращается клиенту без изменений. Ошибки узла 404 и 400 передаются как есть;
/// если узел недоступен, клиент получает 503.
/// </summary>
public sealed class RemoteTwinService : ITwinService
{
    /// <summary>Имя клиента HTTP для обращений к узлам.</summary>
    public const string HttpClientName = "nodes";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly NodeDirectory _directory;
    private readonly IHttpClientFactory _httpClients;

    public RemoteTwinService(NodeDirectory directory, IHttpClientFactory httpClients)
    {
        _directory = directory;
        _httpClients = httpClients;
    }

    /// <summary>
    /// Двойники всех узлов. Двойники недоступного узла показываются со статусом Unknown: оценить их нельзя.
    /// </summary>
    public async Task<IReadOnlyList<TwinSummaryResponse>> GetTwinsAsync(CancellationToken cancellationToken)
    {
        // Если двойник объявлен несколькими узлами (например, узел переименован), берётся доступный.
        var nodes = _directory.Nodes.Where(n => n.Twins.Count > 0).OrderByDescending(n => n.Online).ToList();
        var lists = await Task.WhenAll(nodes.Select(async node =>
        {
            if (node.Online)
            {
                try
                {
                    return await SendAsync<List<TwinSummaryResponse>>(node, HttpMethod.Get, "api/twins", null, cancellationToken);
                }
                catch (TwinUnavailableException)
                {
                }
            }

            return node.Twins.Select(t => new TwinSummaryResponse(t.Id, t.Name, QualityStatus.Unknown, null, null, t.Subsystems)).ToList();
        }));

        return lists.SelectMany(list => list)
            .DistinctBy(t => t.Id)
            .Select(t => t with { ParentId = t.ParentId ?? _directory.ParentOf(t.Id) })
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<TwinResponse> GetTwinAsync(string twinId, CancellationToken cancellationToken)
    {
        var twin = await SendAsync<TwinResponse>(twinId, HttpMethod.Get, "", null, cancellationToken);

        // Узел насоса не знает о станции: надсистема берётся из объявлений узлов.
        return twin with { ParentId = twin.ParentId ?? _directory.ParentOf(twinId) };
    }

    public Task<TwinQualityResponse> GetQualityAsync(string twinId, CancellationToken cancellationToken) =>
        SendAsync<TwinQualityResponse>(twinId, HttpMethod.Get, "/quality", null, cancellationToken);

    public Task<ParameterResponse> GetParameterAsync(string twinId, string parameterId, CancellationToken cancellationToken) =>
        SendAsync<ParameterResponse>(twinId, HttpMethod.Get, Parameter(parameterId), null, cancellationToken);

    public Task<HistoryResponse> GetHistoryAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var query = string.Join("&", new[] { ("from", from), ("to", to) }
            .Where(p => p.Item2 is not null)
            .Select(p => $"{p.Item1}={Format(p.Item2!.Value)}"));
        var path = Parameter(parameterId) + "/history" + (query.Length > 0 ? "?" + query : "");
        return SendAsync<HistoryResponse>(twinId, HttpMethod.Get, path, null, cancellationToken);
    }

    public Task<ValueAtResponse> GetValueAtAsync(string twinId, string parameterId, DateTimeOffset at, CancellationToken cancellationToken) =>
        SendAsync<ValueAtResponse>(twinId, HttpMethod.Get, $"{Parameter(parameterId)}/value?at={Format(at)}", null, cancellationToken);

    public Task<ParameterResponse> SetExpertValueAsync(string twinId, string parameterId, double? value, CancellationToken cancellationToken) =>
        SendAsync<ParameterResponse>(twinId, HttpMethod.Put, $"{Parameter(parameterId)}/expert", new ExpertValueRequest(value), cancellationToken);

    public Task<ParameterResponse> SetCriterionAsync(
        string twinId,
        string parameterId,
        double warning,
        double critical,
        ThresholdDirection direction,
        CancellationToken cancellationToken) =>
        SendAsync<ParameterResponse>(
            twinId, HttpMethod.Put, $"{Parameter(parameterId)}/criterion", new CriterionRequest(warning, critical, direction), cancellationToken);

    public Task<ParameterResponse> RemoveCriterionAsync(string twinId, string parameterId, CancellationToken cancellationToken) =>
        SendAsync<ParameterResponse>(twinId, HttpMethod.Delete, $"{Parameter(parameterId)}/criterion", null, cancellationToken);

    public Task<ParameterResponse> AddParameterAsync(string twinId, AddParameterRequest request, CancellationToken cancellationToken) =>
        SendAsync<ParameterResponse>(twinId, HttpMethod.Post, "/parameters", request, cancellationToken);

    public Task RemoveParameterAsync(string twinId, string parameterId, CancellationToken cancellationToken) =>
        SendAsync<object>(twinId, HttpMethod.Delete, Parameter(parameterId), null, cancellationToken);

    public Task<ParameterResponse> SetSourceAsync(string twinId, string parameterId, SourceRequest? request, CancellationToken cancellationToken) =>
        request is null
            ? SendAsync<ParameterResponse>(twinId, HttpMethod.Delete, $"{Parameter(parameterId)}/source", null, cancellationToken)
            : SendAsync<ParameterResponse>(twinId, HttpMethod.Put, $"{Parameter(parameterId)}/source", request, cancellationToken);

    /// <summary>Команду передаёт узел, который ведёт двойник: через брокер устройству или шлюзу сбора.</summary>
    public Task<CommandResponse> SendCommandAsync(string twinId, string parameterId, double value, CancellationToken cancellationToken) =>
        SendAsync<CommandResponse>(twinId, HttpMethod.Post, $"{Parameter(parameterId)}/command", new CommandRequest(value), cancellationToken);

    /// <summary>Запрос к ресурсу двойника на узле, который его ведёт.</summary>
    /// <param name="path">Путь после <c>api/twins/{twinId}</c>.</param>
    private Task<T> SendAsync<T>(string twinId, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var node = _directory.FindTwinNode(twinId) ?? throw new TwinNotFoundException($"Двойник «{twinId}» не найден.");
        if (!node.Online)
            throw new TwinUnavailableException($"Узел «{node.NodeId}», который ведёт двойник «{twinId}», недоступен.");

        return SendAsync<T>(node, method, $"api/twins/{Uri.EscapeDataString(twinId)}{path}", body, cancellationToken);
    }

    private async Task<T> SendAsync<T>(NodeAnnouncement node, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(node.Url))
            throw new TwinUnavailableException($"Узел «{node.NodeId}» не сообщил адрес REST API (Node:Url).");

        using var request = new HttpRequestMessage(method, new Uri(new Uri(node.Url.TrimEnd('/') + "/"), path));
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        HttpResponseMessage response;
        try
        {
            response = await _httpClients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new TwinUnavailableException($"Узел «{node.NodeId}» не отвечает: {ex.Message}", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NoContent)
                return default!;
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken))!;

            var detail = await ProblemDetailAsync(response, cancellationToken);
            throw response.StatusCode switch
            {
                HttpStatusCode.NotFound => new TwinNotFoundException(detail),
                HttpStatusCode.BadRequest => new TwinValidationException(detail),
                _ => new TwinUnavailableException($"Узел «{node.NodeId}» ответил {(int)response.StatusCode}: {detail}"),
            };
        }
    }

    private static async Task<string> ProblemDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("detail", out var detail) && detail.GetString() is { } text)
                return text;
        }
        catch (JsonException)
        {
        }

        return response.ReasonPhrase ?? response.StatusCode.ToString();
    }

    private static string Parameter(string parameterId) => $"/parameters/{Uri.EscapeDataString(parameterId)}";

    private static string Format(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O", CultureInfo.InvariantCulture));
}
