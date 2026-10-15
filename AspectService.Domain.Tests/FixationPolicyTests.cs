using AspectService.Domain.Model.Temporal;
using static AspectService.Domain.Tests.TestTwins;

namespace AspectService.Domain.Tests;

public class FixationPolicyTests
{
    [Fact]
    public void Constructor_RequiresTimerOrDeltaMin()
    {
        Assert.Throws<ArgumentException>(() => new FixationPolicy(null, null));
    }

    [Fact]
    public void Constructor_RejectsNonPositiveInterval()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixationPolicy(TimeSpan.Zero, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_RejectsNonPositiveDeltaMin(double deltaMin)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixationPolicy(null, deltaMin));
    }

    [Fact]
    public void ShouldFix_FirstValueIsAlwaysFixed()
    {
        var policy = new FixationPolicy(null, 0.5);

        Assert.True(policy.ShouldFix(null, new ParameterSample(At(0), 10)));
    }

    [Theory]
    [InlineData(10.5, false)]
    [InlineData(10.51, true)]
    [InlineData(9.49, true)]
    public void ShouldFix_ByDeltaMin_UsesStrictInequality(double value, bool expected)
    {
        var policy = new FixationPolicy(null, 0.5);
        var lastFixed = new ParameterSample(At(0), 10);

        Assert.Equal(expected, policy.ShouldFix(lastFixed, new ParameterSample(At(1), value)));
    }

    [Theory]
    [InlineData(9.9, false)]
    [InlineData(10, true)]
    public void ShouldFix_ByTimer_WhenIntervalElapsed(double seconds, bool expected)
    {
        var policy = new FixationPolicy(TimeSpan.FromSeconds(10), null);
        var lastFixed = new ParameterSample(At(0), 10);

        Assert.Equal(expected, policy.ShouldFix(lastFixed, new ParameterSample(At(seconds), 10)));
    }
}
