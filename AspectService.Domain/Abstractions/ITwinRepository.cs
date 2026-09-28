using AspectService.Domain.Model;

namespace AspectService.Domain.Abstractions;

/// <summary>Хранилище комплексных моделей цифровых двойников.</summary>
public interface ITwinRepository
{
    IReadOnlyCollection<ComplexModel> GetAll();

    ComplexModel? Find(string id);

    /// <exception cref="ArgumentException">Модель с таким идентификатором уже есть.</exception>
    void Add(ComplexModel model);
}
