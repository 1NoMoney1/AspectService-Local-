namespace AspectService.Infrastructure.Persistence;

/// <summary>Настройки хранения истории параметров (секция <c>History</c>).</summary>
public sealed class HistoryOptions
{
    public const string Section = "History";

    /// <summary>Сохранять историю в файлы JSON Lines. Если выключено, история живёт только в памяти.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Каталог истории; относительный путь отсчитывается от каталога содержимого приложения.</summary>
    public string Directory { get; set; } = "data/history";

    /// <summary>
    /// Сколько истории держать в памяти. Более старые значения остаются только в файлах
    /// и читаются из них по запросу. При запуске из файлов загружается это же окно.
    /// </summary>
    public TimeSpan MemoryRetention { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Как часто новые значения записываются в файлы.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);
}
