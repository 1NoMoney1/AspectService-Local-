namespace AspectService.Domain.Model.Coupling;

/// <summary>
/// Относительная мера: Δ = (vm − ve) / ve · 100 %. При ve = 0 невязка не определена.
/// </summary>
public sealed class RelativeMeasure : IMeasure
{
    public static RelativeMeasure Instance { get; } = new();

    private RelativeMeasure()
    {
    }

    public string Unit(ParameterCore core) => "%";

    public double? Compute(double expert, double measured) =>
        expert == 0 ? null : (measured - expert) / Math.Abs(expert) * 100;
}
