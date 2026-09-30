using System.Text.Json;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Persistence;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

public sealed class JsonHistoryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"aspect-history-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Append_And_Get_KeepTimeOrderAndFullPrecision()
    {
        var store = new JsonHistoryStore(_directory);
        var precise = T0.AddTicks(1234567);

        await store.AppendAsync([Record("voltage", precise, 380.123456789), Record("voltage", T0, 379.5)], default);

        var samples = await store.GetAsync("pump-01", "voltage", null, null, default);
        Assert.Equal(new[] { new ParameterSample(T0, 379.5), new ParameterSample(precise, 380.123456789) }, samples);
    }

    [Fact]
    public async Task Get_FiltersByPeriodAndParameter()
    {
        var store = new JsonHistoryStore(_directory);
        await store.AppendAsync(
        [
            Record("voltage", T0, 1),
            Record("voltage", T0.AddSeconds(10), 2),
            Record("voltage", T0.AddSeconds(20), 3),
            Record("current", T0.AddSeconds(10), 22),
            new HistoryRecord("pump-02", "voltage", new ParameterSample(T0.AddSeconds(10), 99)),
        ], default);

        var middle = await store.GetAsync("pump-01", "voltage", T0.AddSeconds(10), T0.AddSeconds(20), default);
        Assert.Equal(new[] { 2.0, 3.0 }, middle.Select(s => s.Value));

        var untilMiddle = await store.GetAsync("pump-01", "voltage", null, T0.AddSeconds(10), default);
        Assert.Equal(new[] { 1.0, 2.0 }, untilMiddle.Select(s => s.Value));

        Assert.Empty(await store.GetAsync("pump-01", "speed", null, null, default));
    }

    [Theory]
    [InlineData(-5, null, 1.0)]
    [InlineData(0, 1.0, 2.0)]
    [InlineData(5, 1.0, 2.0)]
    [InlineData(10, 2.0, null)]
    [InlineData(15, 2.0, null)]
    public async Task GetNeighbors_ReturnsSurroundingSamples(double seconds, double? before, double? after)
    {
        var store = new JsonHistoryStore(_directory);
        await store.AppendAsync([Record("voltage", T0, 1), Record("voltage", T0.AddSeconds(10), 2)], default);

        var neighbors = await store.GetNeighborsAsync("pump-01", "voltage", T0.AddSeconds(seconds), default);

        Assert.Equal(before, neighbors.Before?.Value);
        Assert.Equal(after, neighbors.After?.Value);
    }

    [Fact]
    public async Task History_IsSplitIntoDailyFiles_AndReadAcrossThem()
    {
        var store = new JsonHistoryStore(_directory);
        var nextDay = T0.AddDays(1);
        var afterTwoDays = T0.AddDays(3);
        await store.AppendAsync([Record("speed", T0, 1), Record("speed", nextDay, 2), Record("speed", afterTwoDays, 3)], default);

        Assert.True(File.Exists(Path.Combine(_directory, "pump-01", "speed", "2026-09-28.jsonl")));
        Assert.True(File.Exists(Path.Combine(_directory, "pump-01", "speed", "2026-09-29.jsonl")));
        Assert.True(File.Exists(Path.Combine(_directory, "pump-01", "speed", "2026-10-01.jsonl")));

        var all = await store.GetAsync("pump-01", "speed", null, null, default);
        Assert.Equal(new[] { 1.0, 2.0, 3.0 }, all.Select(s => s.Value));

        var period = await store.GetAsync("pump-01", "speed", T0.AddHours(1), afterTwoDays, default);
        Assert.Equal(new[] { 2.0, 3.0 }, period.Select(s => s.Value));

        // Между 29.09 и 01.10 нет файла: соседние значения ищутся в других сутках.
        var neighbors = await store.GetNeighborsAsync("pump-01", "speed", T0.AddDays(2), default);
        Assert.Equal(2.0, neighbors.Before?.Value);
        Assert.Equal(3.0, neighbors.After?.Value);
    }

    [Fact]
    public async Task EachLine_IsJsonObjectWithTimestampAndValue()
    {
        var store = new JsonHistoryStore(_directory);
        await store.AppendAsync([Record("speed", T0.AddMilliseconds(250), 1460), Record("speed", T0.AddSeconds(1), 1459.5)], default);

        var lines = await File.ReadAllLinesAsync(store.FilePath("pump-01", "speed", T0));

        Assert.Equal(
            new[]
            {
                """{"timestamp":"2026-09-28T12:00:00.2500000Z","value":1460}""",
                """{"timestamp":"2026-09-28T12:00:01.0000000Z","value":1459.5}""",
            },
            lines);
        Assert.All(lines, line => JsonDocument.Parse(line).Dispose());
    }

    [Fact]
    public async Task Data_SurvivesNewStoreInstance_AndIsAppended()
    {
        await new JsonHistoryStore(_directory).AppendAsync([Record("speed", T0, 1460)], default);

        var reopened = new JsonHistoryStore(_directory);
        await reopened.AppendAsync([Record("speed", T0.AddSeconds(1), 1455)], default);

        Assert.Equal(
            new[] { new ParameterSample(T0, 1460), new ParameterSample(T0.AddSeconds(1), 1455) },
            await reopened.GetAsync("pump-01", "speed", null, null, default));
    }

    [Fact]
    public async Task TruncatedLine_IsSkipped_AndNextRecordStartsOnNewLine()
    {
        var store = new JsonHistoryStore(_directory);
        await store.AppendAsync([Record("speed", T0, 1460)], default);

        // Имитация аварийного завершения посреди записи строки.
        var path = store.FilePath("pump-01", "speed", T0);
        await File.AppendAllTextAsync(path, """{"timestamp":"2026-09-28T12:00:01.0000000Z","val""");

        await store.AppendAsync([Record("speed", T0.AddSeconds(2), 1450)], default);

        Assert.Equal(new[] { 1460.0, 1450.0 }, (await store.GetAsync("pump-01", "speed", null, null, default)).Select(s => s.Value));
        Assert.Equal(1, store.SkippedLines);
    }

    [Fact]
    public async Task Directories_AreCreatedOnFirstWrite()
    {
        var store = new JsonHistoryStore(_directory);

        Assert.Empty(await store.GetAsync("pump-01", "voltage", null, null, default));
        Assert.False(Directory.Exists(_directory));

        await store.AppendAsync([Record("voltage", T0, 380)], default);
        Assert.True(File.Exists(store.FilePath("pump-01", "voltage", T0)));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task UnsafeIdentifiers_AreRejected(string twinId)
    {
        var store = new JsonHistoryStore(_directory);

        await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(twinId, "voltage", null, null, default));
    }

    private static HistoryRecord Record(string parameterId, DateTimeOffset timestamp, double value) =>
        new("pump-01", parameterId, new ParameterSample(timestamp, value));
}
