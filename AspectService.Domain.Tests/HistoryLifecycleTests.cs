using AspectService.Domain.Model;
using AspectService.Domain.Model.Temporal;
using static AspectService.Domain.Tests.TestTwins;

namespace AspectService.Domain.Tests;

/// <summary>
/// Механизмы, на которых строится сохранение истории: событие фиксации, восстановление
/// сохранённой истории и ограничение истории в памяти.
/// </summary>
public class HistoryLifecycleTests
{
    [Fact]
    public void SampleFixed_IsRaisedOnlyForFixedValues()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), 0.5));
        var fixedSamples = Record(twin);

        twin.ApplyReading(ParameterId, 10, At(0));
        twin.ApplyReading(ParameterId, 10.2, At(1));
        twin.ApplyReading(ParameterId, 11, At(2));
        twin.Tick(At(12));

        Assert.Equal(
            new[] { (ParameterId, new ParameterSample(At(0), 10)), (ParameterId, new ParameterSample(At(2), 11)), (ParameterId, new ParameterSample(At(12), 11)) },
            fixedSamples);
    }

    [Fact]
    public void SampleFixed_IsRaisedForComputedParameters()
    {
        var twin = PumpMotor.CreateTwin();
        var fixedSamples = Record(twin);

        PumpMotor.ApplyNominal(twin, PumpMotor.T0);

        Assert.Contains(fixedSamples, s => s.ParameterId == "active_power");
        Assert.Equal(7, fixedSamples.Count);
    }

    [Fact]
    public void ValueAccepted_IsRaisedForEveryAcceptedValueIncludingComputed()
    {
        var twin = Single(new FixationPolicy(TimeSpan.FromSeconds(10), 0.5));
        var accepted = new List<(string ParameterId, ParameterSample Sample)>();
        twin.ValueAccepted += (parameter, sample) => accepted.Add((parameter.Id, sample));

        twin.ApplyReading(ParameterId, 10, At(0));
        twin.ApplyReading(ParameterId, 10.2, At(1));
        twin.ApplyReading(ParameterId, 9, At(0)); // устаревшее значение не принимается
        twin.Tick(At(12));                         // фиксация по таймеру не приносит нового значения

        Assert.Equal(
            new[] { (ParameterId, new ParameterSample(At(0), 10)), (ParameterId, new ParameterSample(At(1), 10.2)) },
            accepted);

        var pump = PumpMotor.CreateTwin();
        var computed = new List<string>();
        pump.ValueAccepted += (parameter, _) => computed.Add(parameter.Id);
        PumpMotor.ApplyNominal(pump, PumpMotor.T0);
        Assert.Contains("active_power", computed);
    }

    [Fact]
    public void RestoreHistory_MakesLastValueCurrent()
    {
        var twin = PumpMotor.CreateTwin();
        var fixedSamples = Record(twin);

        twin.RestoreHistory("voltage", [new ParameterSample(At(0), 378), new ParameterSample(At(10), 399)]);

        var voltage = twin.GetParameter("voltage");
        Assert.Equal(2, voltage.Temporal.History.Count);
        Assert.Equal(new ParameterSample(At(10), 399), voltage.Temporal.Current);
        Assert.Equal(399, voltage.Coupling.MeasuredValue);
        Assert.Equal(5, voltage.Coupling.Residual!.Value, 9);
        Assert.Equal(388.5, voltage.ValueAt(At(5))!.Value, 9);
        Assert.Empty(fixedSamples);
    }

    [Fact]
    public void RestoredHistory_ContinuesWithNewReadings()
    {
        var twin = Single(new FixationPolicy(null, 0.5));
        twin.RestoreHistory(ParameterId, [new ParameterSample(At(0), 10)]);

        // Более старое измерение устарело, небольшое изменение не фиксируется, большое - фиксируется.
        Assert.False(twin.ApplyReading(ParameterId, 50, At(-1)));
        twin.ApplyReading(ParameterId, 10.3, At(1));
        twin.ApplyReading(ParameterId, 11, At(2));

        Assert.Equal(new[] { 10.0, 11.0 }, twin.GetParameter(ParameterId).Temporal.History.Select(s => s.Value));
    }

    [Fact]
    public void RestoreHistory_RequiresParameterWithoutValues()
    {
        var twin = Single();
        twin.ApplyReading(ParameterId, 1, At(0));

        Assert.Throws<InvalidOperationException>(() => twin.RestoreHistory(ParameterId, [new ParameterSample(At(-10), 1)]));
    }

    [Fact]
    public void RestoreHistory_RejectsUnorderedOrInvalidValues()
    {
        Assert.Throws<ArgumentException>(() =>
            Single().RestoreHistory(ParameterId, [new ParameterSample(At(10), 1), new ParameterSample(At(0), 2)]));
        Assert.Throws<ArgumentException>(() =>
            Single().RestoreHistory(ParameterId, [new ParameterSample(At(0), double.NaN)]));
    }

    [Fact]
    public void TrimHistory_KeepsRecentValuesAndLastFixed()
    {
        var twin = Single(new FixationPolicy(null, 0.5));
        twin.ApplyReading(ParameterId, 1, At(0));
        twin.ApplyReading(ParameterId, 2, At(10));
        twin.ApplyReading(ParameterId, 3, At(20));

        Assert.Equal(1, twin.TrimHistory(At(5)));
        Assert.Equal(new[] { At(10), At(20) }, twin.GetParameter(ParameterId).Temporal.History.Select(s => s.Timestamp));

        // Даже если все значения старше границы, последнее зафиксированное остаётся.
        Assert.Equal(1, twin.TrimHistory(At(100)));
        Assert.Equal(new ParameterSample(At(20), 3), Assert.Single(twin.GetParameter(ParameterId).Temporal.History));
    }

    [Fact]
    public void Interpolate_WorksOnExternalPoints()
    {
        ParameterSample[] points = [new(At(0), 10), new(At(10), 20)];

        Assert.Equal(15, ParameterTemporal.Interpolate(points, At(5), InterpolationMode.Linear));
        Assert.Equal(10, ParameterTemporal.Interpolate(points, At(5), InterpolationMode.Step));
        Assert.Null(ParameterTemporal.Interpolate(points, At(-1), InterpolationMode.Linear));
        Assert.Null(ParameterTemporal.Interpolate([], At(0), InterpolationMode.Linear));
    }

    private static List<(string ParameterId, ParameterSample Sample)> Record(TwinObject twin)
    {
        var samples = new List<(string, ParameterSample)>();
        twin.SampleFixed += (parameter, sample) => samples.Add((parameter.Id, sample));
        return samples;
    }
}
