using System.Collections.Concurrent;
using AspectService.Domain.Abstractions;
using AspectService.Domain.Model;

namespace AspectService.Infrastructure.Persistence;

/// <summary>
/// Хранилище моделей в памяти процесса: состояние и история теряются при перезапуске
/// (хранение истории в SQLite - шаг 5).
/// </summary>
public sealed class InMemoryTwinRepository : ITwinRepository
{
    private readonly ConcurrentDictionary<string, ComplexModel> _models = new();

    public IReadOnlyCollection<ComplexModel> GetAll() =>
        _models.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();

    public ComplexModel? Find(string id) => _models.GetValueOrDefault(id);

    public void Add(ComplexModel model)
    {
        if (!_models.TryAdd(model.Id, model))
            throw new ArgumentException($"Двойник «{model.Id}» уже зарегистрирован.", nameof(model));
    }
}
