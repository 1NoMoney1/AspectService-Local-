using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;

namespace AspectService.Domain.Abstractions;

/// <summary>
/// Хранилище настроек параметров, изменённых во время работы (экспертные значения ve, критерии оценки
/// и привязки к точкам данных устройств). Сохранённые настройки имеют приоритет над описанием двойника
/// и применяются к нему при запуске, поэтому изменения переживают перезапуск.
/// </summary>
public interface ITwinSettingsStore
{
    /// <summary>Сохранённые настройки параметров двойника по идентификаторам параметров.</summary>
    IReadOnlyDictionary<string, ParameterSettings> Load(string twinId);

    /// <summary>Сохраняет настройки одного параметра; настройки остальных параметров не меняются.</summary>
    void Save(string twinId, string parameterId, ParameterSettings settings);

    /// <summary>Изменённые привязки параметров двойника к источникам; <c>null</c> - привязка снята.</summary>
    IReadOnlyDictionary<string, DataSource?> LoadSources(string twinId);

    /// <summary>Сохраняет привязку одного параметра (<c>null</c> - привязка снята).</summary>
    void SaveSource(string twinId, string parameterId, DataSource? source);
}
