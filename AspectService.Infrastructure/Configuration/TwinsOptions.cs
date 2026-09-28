namespace AspectService.Infrastructure.Configuration;

/// <summary>Где искать описания двойников (секция <c>Twins</c>).</summary>
public sealed class TwinsOptions
{
    public const string Section = "Twins";

    /// <summary>Каталог с файлами <c>*.json</c>; относительный путь отсчитывается от каталога приложения.</summary>
    public string Directory { get; set; } = "Twins";
}
