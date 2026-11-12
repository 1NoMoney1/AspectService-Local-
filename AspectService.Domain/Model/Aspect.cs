namespace AspectService.Domain.Model;

/// <summary>
/// Аспект объекта - множество параметров P_A(i), описывающих одну сторону устройства
/// (электрическую, тепловую, механическую и т. д.).
/// </summary>
public sealed class Aspect
{
    private readonly List<Parameter> _parameters = new();

    internal Aspect(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<Parameter> Parameters => _parameters;

    internal void Add(Parameter parameter) => _parameters.Add(parameter);

    internal void Remove(Parameter parameter) => _parameters.Remove(parameter);
}
