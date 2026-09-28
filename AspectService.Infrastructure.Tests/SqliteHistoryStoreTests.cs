using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using AspectService.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using static AspectService.Infrastructure.Tests.TestEnvironment;

namespace AspectService.Infrastructure.Tests;

public sealed class SqliteHistoryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"aspect-history-{Guid.NewGuid():N}");

    private string DatabasePath => Path.Combine(_directory, "history.db");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Append_And_Get_KeepTimeOrderAndFullPrecision()
    {
        var store = new SqliteHistoryStore(DatabasePath);
        var precise = T0.AddTicks(1234567);

        await store.AppendAsync([Record("voltage", precise, 380.123456789), Record("voltage", T0, 379.5)], default);

        var samples = await store.GetAsync("pump-01", "voltage", null, null, default);
        Assert.Equal(new[] { new ParameterSample(T0, 379.5), new ParameterSample(precise, 380.123456789) }, samples);
    }

    [Fact]
    public async Task Get_FiltersByPeriodAndParameter()
    {
        var store = new SqliteHistoryStore(DatabasePath);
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
        var store = new SqliteHistoryStore(DatabasePath);
        await store.AppendAsync([Record("voltage", T0, 1), Record("voltage", T0.AddSeconds(10), 2)], default);

        var neighbors = await store.GetNeighborsAsync("pump-01", "voltage", T0.AddSeconds(seconds), default);

        Assert.Equal(before, neighbors.Before?.Value);
        Assert.Equal(after, neighbors.After?.Value);
    }

    [Fact]
    public async Task Data_SurvivesNewStoreInstance()
    {
        await new SqliteHistoryStore(DatabasePath).AppendAsync([Record("speed", T0, 1460)], default);

        var reopened = new SqliteHistoryStore(DatabasePath);

        Assert.Equal(new ParameterSample(T0, 1460), Assert.Single(await reopened.GetAsync("pump-01", "speed", null, null, default)));
    }

    [Fact]
    public async Task ReadableView_ShowsIsoTime()
    {
        var store = new SqliteHistoryStore(DatabasePath);
        await store.AppendAsync([Record("speed", T0.AddMilliseconds(250), 1460)], default);

        await using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT time FROM samples_readable";

        Assert.Equal("2026-09-28T12:00:00.250Z", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Database_IsCreatedOnFirstUse()
    {
        var store = new SqliteHistoryStore(DatabasePath);
        Assert.False(File.Exists(DatabasePath));

        Assert.Empty(await store.GetAsync("pump-01", "voltage", null, null, default));
        Assert.True(File.Exists(DatabasePath));
    }

    private static HistoryRecord Record(string parameterId, DateTimeOffset timestamp, double value) =>
        new("pump-01", parameterId, new ParameterSample(timestamp, value));
}
