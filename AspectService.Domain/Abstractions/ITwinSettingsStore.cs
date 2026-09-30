using AspectService.Domain.Model;

namespace AspectService.Domain.Abstractions;

/// <summary>
/// Хранилище настроек параметров, изменённых во время работы (экспертные значения ve
/// и критерии оценки). Сохранённые настройки имеют приоритет над описанием двойника
/// и применяются к нему при запуске, поэтому изменения переживают перезапуск.
/// </summary>
public interface ITwinSettingsStore
{
    /// <summary>Сохранённые настройки параметров двойника по идентификаторам параметров.</summary>
    IReadOnlyDictionary<string, ParameterSettings> Load(string twinId);

    /// <summary>Сохраняет настройки одного параметра; настройки остальных параметров не меняются.</summary>
    void Save(string twinId, string parameterId, ParameterSettings settings);
}
