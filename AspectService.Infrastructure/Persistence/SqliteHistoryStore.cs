using AspectService.Domain.Abstractions;
using AspectService.Domain.Model.Temporal;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AspectService.Infrastructure.Persistence;

/// <summary>
/// История параметров в файле SQLite. Время хранится в тиках UTC (<see cref="DateTimeOffset.UtcTicks"/>),
/// чтобы значения читались обратно без потери точности. Для просмотра в любом клиенте SQLite
/// есть представление <c>samples_readable</c> со временем в формате ISO 8601.
/// </summary>
/// <remarks>База и таблицы создаются при первом обращении.</remarks>
public sealed class SqliteHistoryStore : IHistoryStore
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS samples (
            twin_id      TEXT    NOT NULL,
            parameter_id TEXT    NOT NULL,
            timestamp    INTEGER NOT NULL,
            value        REAL    NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_samples_parameter_time ON samples (twin_id, parameter_id, timestamp);

        CREATE VIEW IF NOT EXISTS samples_readable AS
        SELECT twin_id,
               parameter_id,
               strftime('%Y-%m-%dT%H:%M:%fZ', (timestamp - 621355968000000000) / 10000000.0, 'unixepoch') AS time,
               value
        FROM samples;
        """;

    private const string Columns = "SELECT timestamp, value FROM samples WHERE twin_id = $twin AND parameter_id = $parameter";

    private readonly string _connectionString;
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private volatile bool _initialized;

    public SqliteHistoryStore(IOptions<HistoryOptions> options, IHostEnvironment environment)
        : this(Path.Combine(environment.ContentRootPath, options.Value.DatabasePath))
    {
    }

    public SqliteHistoryStore(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);

        // Без пула соединений файл базы не остаётся открытым между операциями.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task AppendAsync(IReadOnlyCollection<HistoryRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return;

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO samples (twin_id, parameter_id, timestamp, value) VALUES ($twin, $parameter, $timestamp, $value)";
        var twin = command.Parameters.Add("$twin", SqliteType.Text);
        var parameter = command.Parameters.Add("$parameter", SqliteType.Text);
        var timestamp = command.Parameters.Add("$timestamp", SqliteType.Integer);
        var value = command.Parameters.Add("$value", SqliteType.Real);

        foreach (var record in records)
        {
            twin.Value = record.TwinId;
            parameter.Value = record.ParameterId;
            timestamp.Value = record.Sample.Timestamp.UtcTicks;
            value.Value = record.Sample.Value;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ParameterSample>> GetAsync(
        string twinId,
        string parameterId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Command(
            connection,
            twinId,
            parameterId,
            $"{Columns} AND ($from IS NULL OR timestamp >= $from) AND ($to IS NULL OR timestamp <= $to) ORDER BY timestamp, rowid");
        command.Parameters.AddWithValue("$from", (object?)from?.UtcTicks ?? DBNull.Value);
        command.Parameters.AddWithValue("$to", (object?)to?.UtcTicks ?? DBNull.Value);

        return await ReadAsync(command, cancellationToken);
    }

    public async Task<(ParameterSample? Before, ParameterSample? After)> GetNeighborsAsync(
        string twinId,
        string parameterId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        await using var before = Command(connection, twinId, parameterId,
            $"{Columns} AND timestamp <= $at ORDER BY timestamp DESC, rowid DESC LIMIT 1");
        before.Parameters.AddWithValue("$at", at.UtcTicks);

        await using var after = Command(connection, twinId, parameterId,
            $"{Columns} AND timestamp > $at ORDER BY timestamp, rowid LIMIT 1");
        after.Parameters.AddWithValue("$at", at.UtcTicks);

        var beforeSamples = await ReadAsync(before, cancellationToken);
        var afterSamples = await ReadAsync(after, cancellationToken);
        return (beforeSamples.Count > 0 ? beforeSamples[0] : null, afterSamples.Count > 0 ? afterSamples[0] : null);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        await EnsureCreatedAsync(cancellationToken);
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private async Task EnsureCreatedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return;

        await _initialization.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = Schema;
            await command.ExecuteNonQueryAsync(cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initialization.Release();
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, string twinId, string parameterId, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$twin", twinId);
        command.Parameters.AddWithValue("$parameter", parameterId);
        return command;
    }

    private static async Task<IReadOnlyList<ParameterSample>> ReadAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var samples = new List<ParameterSample>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            samples.Add(new ParameterSample(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetDouble(1)));
        return samples;
    }
}
