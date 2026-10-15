using AspectService.Domain.Model;

namespace AspectService.Domain.Tests;

public class ParameterCoreTests
{
    [Fact]
    public void Constructor_RejectsMinGreaterThanMax()
    {
        Assert.Throws<ArgumentException>(() =>
            new ParameterCore("p", "Параметр", ParameterType.Real, 10, 0, 5, "ед."));
    }

    [Fact]
    public void Constructor_RejectsInitOutsideDomain()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ParameterCore("p", "Параметр", ParameterType.Real, 0, 10, 11, "ед."));
    }

    [Fact]
    public void Constructor_RejectsEmptyId()
    {
        Assert.Throws<ArgumentException>(() =>
            new ParameterCore(" ", "Параметр", ParameterType.Real, 0, 10, 0, "ед."));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(-0.001, false)]
    [InlineData(10.001, false)]
    public void IsInDomain_IncludesBounds(double value, bool expected)
    {
        var core = new ParameterCore("p", "Параметр", ParameterType.Real, 0, 10, 0, "ед.");

        Assert.Equal(expected, core.IsInDomain(value));
    }

    [Theory]
    [InlineData(ParameterType.Real, 2.5, true)]
    [InlineData(ParameterType.Real, double.NaN, false)]
    [InlineData(ParameterType.Real, double.PositiveInfinity, false)]
    [InlineData(ParameterType.Integer, 3, true)]
    [InlineData(ParameterType.Integer, 2.5, false)]
    [InlineData(ParameterType.Boolean, 0, true)]
    [InlineData(ParameterType.Boolean, 1, true)]
    [InlineData(ParameterType.Boolean, 0.5, false)]
    public void Conforms_ChecksValueAgainstType(ParameterType type, double value, bool expected)
    {
        var core = new ParameterCore("p", "Параметр", type, 0, 10, 0, "ед.");

        Assert.Equal(expected, core.Conforms(value));
    }
}
