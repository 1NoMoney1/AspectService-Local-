using System.Text.Json;
using AspectService.API.Contracts;

namespace AspectService.API.Tests;

public class HistoryPersistenceApiTests
{
    private const string Voltage = "/api/twins/pump-01/parameters/voltage";

    [Fact]
    public async Task History_And_State_SurviveRestart()
    {
        var data = ApiFactory.NewDataDirectory();
        try
        {
            List<SampleResponse> before;
            await using (var first = new ApiFactory(data))
            {
                await first.WaitForAsync<ParameterResponse>(Voltage, p => p.Temporal.HistoryCount >= 2, "два значения в истории");
                before = (await first.GetAsync<HistoryResponse>($"{Voltage}/history")).Samples.ToList();
            }

            // Второй запуск без симулятора: всё, что есть у двойника, восстановлено из файлов истории.
            await using var second = new ApiFactory(data, new Dictionary<string, string?> { ["Simulator:Enabled"] = "false" });

            var after = await second.GetAsync<HistoryResponse>($"{Voltage}/history");
            Assert.Equal(before, after.Samples.Take(before.Count));

            var voltage = await second.GetAsync<ParameterResponse>(Voltage);
            var current = voltage.Temporal.Current!;
            Assert.Contains(current, after.Samples);
            Assert.True(current.Timestamp >= before[^1].Timestamp);
            Assert.Equal(current.Value, voltage.Coupling.Measured);

            var twin = await second.GetAsync<TwinResponse>("/api/twins/pump-01");
            Assert.All(twin.Aspects.SelectMany(a => a.Parameters), p => Assert.NotNull(p.Coupling.Measured));
        }
        finally
        {
            ApiFactory.DeleteDataDirectory(data);
        }
    }

    [Fact]
    public async Task HistoryFiles_AreJsonLines_MatchingApi()
    {
        await using var api = new ApiFactory();
        await api.WaitForAsync<ParameterResponse>(Voltage, p => p.Temporal.HistoryCount >= 2, "два значения в истории");

        // Значения записываются раз в 200 мс; ждём, пока в файле окажутся хотя бы два.
        var directory = Path.Combine(api.HistoryDirectory, "pump-01", "voltage");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        List<SampleResponse> fromFiles;
        while (true)
        {
            fromFiles = Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*.jsonl").Order()
                    .SelectMany(File.ReadAllLines)
                    .Select(line => JsonSerializer.Deserialize<SampleResponse>(line, ApiFactory.Json)!)
                    .ToList()
                : [];
            if (fromFiles.Count >= 2)
                break;
            Assert.False(timeout.IsCancellationRequested, "Не дождались записи истории в файлы");
            await Task.Delay(100);
        }

        var history = await api.GetAsync<HistoryResponse>($"{Voltage}/history");
        Assert.Equal(fromFiles, history.Samples.Take(fromFiles.Count));
    }

    [Fact]
    public async Task HistoryOlderThanMemoryWindow_IsReadFromFiles()
    {
        // Окно в памяти 1 с: всё, что старше, остаётся только в файлах истории.
        await using var api = new ApiFactory(settings: new Dictionary<string, string?>
        {
            ["History:MemoryRetention"] = "00:00:01",
            ["History:FlushInterval"] = "00:00:00.100",
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HistoryResponse history;
        while (true)
        {
            history = await api.GetAsync<HistoryResponse>($"{Voltage}/history");
            var inMemory = (await api.GetAsync<ParameterResponse>(Voltage)).Temporal.HistoryCount;
            if (history.Samples.Count > inMemory + 1)
                break;
            Assert.False(timeout.IsCancellationRequested, "Не дождались вытеснения истории из памяти");
            await Task.Delay(200);
        }

        var timestamps = history.Samples.Select(s => s.Timestamp).ToList();
        Assert.Equal(timestamps.Order(), timestamps);

        var first = history.Samples[0];
        var at = Uri.EscapeDataString(first.Timestamp.ToString("O"));
        var valueAt = await api.GetAsync<ValueAtResponse>($"{Voltage}/value?at={at}");
        Assert.Equal(first.Value, valueAt.Value);

        var period = await api.GetAsync<HistoryResponse>($"{Voltage}/history?from={at}&to={at}");
        Assert.Equal(first, Assert.Single(period.Samples));
    }
}
