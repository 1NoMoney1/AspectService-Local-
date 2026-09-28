using AspectService.Domain.Model;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Infrastructure.Persistence;

namespace AspectService.Infrastructure.Tests;

public class InMemoryTwinRepositoryTests
{
    [Fact]
    public void Add_Find_GetAll()
    {
        var repository = new InMemoryTwinRepository();
        repository.Add(Model("b"));
        repository.Add(Model("a"));

        Assert.Equal("a", repository.Find("a")?.Id);
        Assert.Null(repository.Find("c"));
        Assert.Equal(new[] { "a", "b" }, repository.GetAll().Select(m => m.Id));
    }

    [Fact]
    public void Add_RejectsDuplicateId()
    {
        var repository = new InMemoryTwinRepository();
        repository.Add(Model("a"));

        Assert.Throws<ArgumentException>(() => repository.Add(Model("a")));
    }

    private static ComplexModel Model(string id) => new(new TwinObject(id, id), new QualimetricModel([]));
}
