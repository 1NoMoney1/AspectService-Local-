using AspectService.Domain.Model;
using AspectService.Domain.Model.Temporal;
using static AspectService.Domain.Tests.TestTwins;

namespace AspectService.Domain.Tests;

public class ParameterTemporalTests
{
    [Fact]
    public void DeltaMin_IsMeasuredFromLastFixedValue()
    {
        var twin = Single(new FixationPolicy(null, 0.5));

        twin.ApplyReading(ParameterId, 10.0, At(0));
        twin.ApplyReading(ParameterId, 10.3, At(1));
        twin.ApplyReading(ParameterId, 10.6, At(2));

        var temporal = twin.GetParameter(ParameterId).Temporal;
        Assert.Equal(new[] { 10.0, 10.6 }, temporal.History.Select(s => s.Value));
        Assert.Equal(new ParameterSample(At(2), 10.6), temporal.Current);
    }

    [Fact]
    public void Timer_FixesUnchangedValueAfterInterval()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), null));

        twin.ApplyReading(ParameterId, 10, At(0));
        twin.ApplyReading(ParameterId, 10, At(5));
        twin.ApplyReading(ParameterId, 10, At(10));

        Assert.Equal(new[] { At(0), At(10) }, twin.GetParameter(ParameterId).Temporal.History.Select(s => s.Timestamp));
    }

    [Fact]
    public void Tick_FixesCurrentValueWithoutNewReadings()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), null));
        twin.ApplyReading(ParameterId, 42, At(0));

        Assert.Equal(0, twin.Tick(At(5)));
        Assert.Equal(1, twin.Tick(At(10)));

        var temporal = twin.GetParameter(ParameterId).Temporal;
        Assert.Equal(new ParameterSample(At(10), 42), temporal.History[^1]);
        Assert.Equal(new ParameterSample(At(0), 42), temporal.Current);
    }

    [Fact]
    public void Tick_KeepsFixingDuringLongSilence()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), null));
        twin.ApplyReading(ParameterId, 42, At(0));
        twin.ApplyReading(ParameterId, 42, At(5));

        Assert.Equal(0, twin.Tick(At(10)));
        Assert.Equal(1, twin.Tick(At(15)));
        Assert.Equal(0, twin.Tick(At(20)));
        Assert.Equal(1, twin.Tick(At(25)));

        Assert.Equal(new[] { At(0), At(15), At(25) }, twin.GetParameter(ParameterId).Temporal.History.Select(s => s.Timestamp));
    }

    [Fact]
    public void Tick_DoesNotOvertakeReadingInTransit()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), null));
        twin.ApplyReading(ParameterId, 42, At(0));
        twin.ApplyReading(ParameterId, 42, At(9));

        // Таймер срабатывает в момент 10.5, а измерение, снятое в момент 10, приходит позже.
        Assert.Equal(0, twin.Tick(At(10.5)));
        Assert.True(twin.ApplyReading(ParameterId, 43, At(10)));

        Assert.Equal(new[] { At(0), At(10) }, twin.GetParameter(ParameterId).Temporal.History.Select(s => s.Timestamp));
    }

    [Fact]
    public void Tick_DoesNothingWithoutTimer()
    {
        var twin = Single(new FixationPolicy(null, 0.5));
        twin.ApplyReading(ParameterId, 42, At(0));

        Assert.Equal(0, twin.Tick(At(3600)));
    }

    [Fact]
    public void StaleReading_IsIgnored()
    {
        var twin = Single();
        twin.ApplyReading(ParameterId, 10, At(10));

        var accepted = twin.ApplyReading(ParameterId, 50, At(5));

        var parameter = twin.GetParameter(ParameterId);
        Assert.False(accepted);
        Assert.Equal(10, parameter.Coupling.MeasuredValue);
        Assert.Equal(new ParameterSample(At(10), 10), parameter.Temporal.Current);
    }

    [Fact]
    public void ReadingOlderThanTimerFixation_IsIgnored()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), null));
        twin.ApplyReading(ParameterId, 10, At(0));
        twin.Tick(At(10));

        Assert.False(twin.ApplyReading(ParameterId, 20, At(7)));
    }

    [Fact]
    public void ValueAt_InterpolatesLinearlyForReal()
    {
        var twin = Single(new FixationPolicy(null, 0.5));
        twin.ApplyReading(ParameterId, 10, At(0));
        twin.ApplyReading(ParameterId, 20, At(10));

        var parameter = twin.GetParameter(ParameterId);
        Assert.Null(parameter.ValueAt(At(-1)));
        Assert.Equal(10, parameter.ValueAt(At(0)));
        Assert.Equal(15, parameter.ValueAt(At(5))!.Value, 9);
        Assert.Equal(20, parameter.ValueAt(At(10)));
        Assert.Equal(20, parameter.ValueAt(At(100)));
    }

    [Fact]
    public void ValueAt_UsesCurrentValueNotYetFixed()
    {
        var twin = Single(new FixationPolicy(null, 0.5));
        twin.ApplyReading(ParameterId, 10.0, At(0));
        twin.ApplyReading(ParameterId, 10.2, At(10));

        var parameter = twin.GetParameter(ParameterId);
        Assert.Single(parameter.Temporal.History);
        Assert.Equal(10.1, parameter.ValueAt(At(5))!.Value, 9);
    }

    [Fact]
    public void ValueAt_IsStepwiseForInteger()
    {
        var twin = Single(new FixationPolicy(null, 0.5), type: ParameterType.Integer);
        twin.ApplyReading(ParameterId, 1, At(0));
        twin.ApplyReading(ParameterId, 5, At(10));

        Assert.Equal(1, twin.GetParameter(ParameterId).ValueAt(At(9)));
    }

    [Fact]
    public void ValueAt_IsNullWithoutValues()
    {
        Assert.Null(Single().GetParameter(ParameterId).ValueAt(At(0)));
    }
}
