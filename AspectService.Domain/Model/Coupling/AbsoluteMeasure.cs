namespace AspectService.Domain.Model.Coupling;

/// <summary>Абсолютная мера: Δ = vm − ve, в единицах параметра.</summary>
public sealed class AbsoluteMeasure : IMeasure
{
    public static AbsoluteMeasure Instance { get; } = new();

    private AbsoluteMeasure()
    {
    }

    public string Unit(ParameterCore core) => core.Dimension;

    public double? Compute(double expert, double measured) => measured - expert;
}
