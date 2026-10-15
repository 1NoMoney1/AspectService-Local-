using AspectService.Domain.Model.Coupling;

namespace AspectService.Domain.Tests;

public class MeasureTests
{
    [Theory]
    [InlineData(80, 125, 45)]
    [InlineData(80, 30, -50)]
    [InlineData(1.8, 1.8, 0)]
    public void Absolute_IsMeasuredMinusExpert(double expert, double measured, double expected)
    {
        Assert.Equal(expected, AbsoluteMeasure.Instance.Compute(expert, measured)!.Value, 9);
    }

    [Theory]
    [InlineData(100, 110, 10)]
    [InlineData(380, 361, -5)]
    [InlineData(-50, -40, 20)]
    public void Relative_IsPercentOfExpert(double expert, double measured, double expected)
    {
        Assert.Equal(expected, RelativeMeasure.Instance.Compute(expert, measured)!.Value, 9);
    }

    [Fact]
    public void Relative_IsUndefinedForZeroExpert()
    {
        Assert.Null(RelativeMeasure.Instance.Compute(0, 5));
    }
}
