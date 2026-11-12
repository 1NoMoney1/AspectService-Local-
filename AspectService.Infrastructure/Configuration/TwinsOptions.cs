namespace AspectService.Infrastructure.Configuration;

/// <summary>Где искать описания двойников и хранить изменённые настройки (секция <c>Twins</c>).</summary>
public sealed class TwinsOptions
{
    public const string Section = "Twins";

    /// <summary>Каталог с файлами <c>*.json</c>; относительный путь отсчитывается от каталога приложения.</summary>
    public string Directory { get; set; } = "Twins";

    /// <summary>
    /// Каталог с настройками, изменёнными через API (ve и критерии оценки), по файлу на двойник;
    /// относительный путь отсчитывается от каталога содержимого приложения, как и каталог истории.
    /// </summary>
    public string SettingsDirectory { get; set; } = "data/settings";

    /// <summary>
    /// Наибольший возраст данных параметра. Если значение не обновлялось дольше (устройство молчит, связь
    /// потеряна, привязка ведёт в никуда), параметр оценивается как Unknown, а не по последнему значению.
    /// Должен быть больше периода, с которым устройства передают данные; <c>00:00:00</c> выключает проверку.
    /// </summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(15);
}
