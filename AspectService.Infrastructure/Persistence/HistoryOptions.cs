namespace AspectService.Infrastructure.Persistence;

/// <summary>Настройки хранения истории параметров (секция <c>History</c>).</summary>
public sealed class HistoryOptions
{
    public const string Section = "History";

    /// <summary>Сохранять историю в SQLite. Если выключено, история живёт только в памяти.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Файл базы SQLite; относительный путь отсчитывается от каталога содержимого приложения.</summary>
    public string DatabasePath { get; set; } = "data/history.db";

    /// <summary>
    /// Сколько истории держать в памяти. Более старые значения остаются только в базе
    /// и читаются из неё по запросу. При запуске из базы загружается это же окно.
    /// </summary>
    public TimeSpan MemoryRetention { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Как часто новые значения записываются в базу.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);
}
