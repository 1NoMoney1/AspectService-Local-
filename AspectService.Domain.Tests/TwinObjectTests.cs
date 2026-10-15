using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Temporal;
using static AspectService.Domain.Tests.TestTwins;

namespace AspectService.Domain.Tests;

public class TwinObjectTests
{
    private static readonly FixationPolicy Fixation = new(null, 0.01);

    [Fact]
    public void AddAspect_RejectsDuplicateId()
    {
        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "Аспект");

        Assert.Throws<ArgumentException>(() => twin.AddAspect("a", "Другой"));
    }

    [Fact]
    public void AddParameter_RejectsDuplicateIdAcrossAspects()
    {
        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "A");
        twin.AddAspect("b", "B");
        twin.AddParameter("a", Primary("x"));

        Assert.Throws<ArgumentException>(() => twin.AddParameter("b", Primary("x")));
    }

    [Fact]
    public void AddParameter_RejectsUnknownAspect()
    {
        var twin = new TwinObject("twin", "Объект");

        Assert.Throws<KeyNotFoundException>(() => twin.AddParameter("a", Primary("x")));
    }

    [Fact]
    public void AddParameter_RequiresEvalInputsToBeAddedFirst()
    {
        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "A");
        twin.AddParameter("a", Primary("x"));

        var error = Assert.Throws<ArgumentException>(() => twin.AddParameter("a", Sum("s", "x", "y")));
        Assert.Contains("y", error.Message);
    }

    [Fact]
    public void AddParameter_RejectsExpertValueOutsideDomain()
    {
        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "A");

        Assert.Throws<ArgumentOutOfRangeException>(() => twin.AddParameter("a", Primary("x"), expertValue: 1000));
        Assert.Empty(twin.Parameters);
    }

    [Fact]
    public void SetExpertValue_ChangesResidual()
    {
        var twin = Single(expertValue: 10);
        twin.ApplyReading(ParameterId, 12, At(0));
        var coupling = twin.GetParameter(ParameterId).Coupling;
        Assert.Equal(2, coupling.Residual);

        twin.SetExpertValue(ParameterId, 11);
        Assert.Equal(1, coupling.Residual);

        twin.SetExpertValue(ParameterId, null);
        Assert.Null(coupling.Residual);
    }

    [Fact]
    public void SetExpertValue_RejectsValueOutsideDomain()
    {
        var twin = Single(max: 100);

        Assert.Throws<ArgumentOutOfRangeException>(() => twin.SetExpertValue(ParameterId, 101));
    }

    [Fact]
    public void ApplyReading_SetsMeasuredValueAndResidual()
    {
        var twin = PumpMotor.CreateTwin();

        twin.ApplyReading("voltage", 399, PumpMotor.T0);

        var coupling = twin.GetParameter("voltage").Coupling;
        Assert.Equal(380, coupling.ExpertValue);
        Assert.Equal(399, coupling.MeasuredValue);
        Assert.Equal(5, coupling.Residual!.Value, 9);
    }

    [Fact]
    public void ApplyReading_RejectsUnknownParameter()
    {
        Assert.Throws<KeyNotFoundException>(() => Single().ApplyReading("missing", 1, At(0)));
    }

    [Fact]
    public void ApplyReading_RejectsSecondaryParameter()
    {
        var twin = PumpMotor.CreateTwin();

        Assert.Throws<InvalidOperationException>(() => twin.ApplyReading("active_power", 12, PumpMotor.T0));
    }

    [Fact]
    public void ApplyReading_RejectsValueNotConformingToType()
    {
        Assert.Throws<ArgumentException>(() => Single().ApplyReading(ParameterId, double.NaN, At(0)));
        Assert.Throws<ArgumentException>(() =>
            Single(type: ParameterType.Boolean, min: 0, max: 1).ApplyReading(ParameterId, 0.5, At(0)));
    }

    [Fact]
    public void ApplyReading_AcceptsValueOutsideDomain()
    {
        // Выход за область определения - признак аварии или отказа датчика; значение сохраняется
        // и оценивается квалиметрической моделью как критическое.
        var twin = Single(max: 100);

        Assert.True(twin.ApplyReading(ParameterId, 150, At(0)));
        Assert.Equal(150, twin.GetParameter(ParameterId).Coupling.MeasuredValue);
    }

    [Fact]
    public void Eval_WaitsUntilAllInputsAreKnown()
    {
        var twin = PumpMotor.CreateTwin();
        var power = twin.GetParameter("active_power");

        twin.ApplyReading("voltage", 380, PumpMotor.T0);
        twin.ApplyReading("current", 22, PumpMotor.T0);
        Assert.Null(power.Coupling.MeasuredValue);

        twin.ApplyReading("power_factor", 0.85, PumpMotor.T0);
        Assert.Equal(Math.Sqrt(3) * 380 * 22 * 0.85 / 1000, power.Coupling.MeasuredValue!.Value, 9);
    }

    [Fact]
    public void Eval_RecomputesOnlyDependentParameters()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        var power = twin.GetParameter("active_power");

        twin.ApplyReading("winding_temperature", 90, PumpMotor.T0.AddSeconds(1));
        Assert.Equal(PumpMotor.T0, power.Temporal.Current!.Value.Timestamp);

        twin.ApplyReading("current", 25, PumpMotor.T0.AddSeconds(2));
        Assert.Equal(PumpMotor.T0.AddSeconds(2), power.Temporal.Current!.Value.Timestamp);
        Assert.Equal(Math.Sqrt(3) * 380 * 25 * 0.85 / 1000, power.Coupling.MeasuredValue!.Value, 9);
    }

    [Fact]
    public void Eval_PropagatesThroughChainOfSecondaryParameters()
    {
        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "A");
        twin.AddParameter("a", Primary("x"));
        twin.AddParameter("a", Primary("y"));
        twin.AddParameter("a", Sum("s", "x", "y"));
        twin.AddParameter("a", Sum("t", "s", "x"));

        twin.ApplyReading("x", 1, At(0));
        twin.ApplyReading("y", 2, At(0));
        Assert.Equal(3, twin.GetParameter("s").Coupling.MeasuredValue);
        Assert.Equal(4, twin.GetParameter("t").Coupling.MeasuredValue);

        twin.ApplyReading("y", 5, At(1));
        Assert.Equal(6, twin.GetParameter("s").Coupling.MeasuredValue);
        Assert.Equal(7, twin.GetParameter("t").Coupling.MeasuredValue);
    }

    [Fact]
    public void Eval_DoesNotMoveSecondaryParameterBackInTime()
    {
        var twin = PumpMotor.CreateTwin();
        PumpMotor.ApplyNominal(twin, PumpMotor.T0);
        twin.ApplyReading("current", 22, PumpMotor.T0.AddSeconds(10));

        // Напряжение пришло с более ранней меткой, чем ток, но позже, чем прошлое напряжение.
        Assert.True(twin.ApplyReading("voltage", 400, PumpMotor.T0.AddSeconds(5)));

        var power = twin.GetParameter("active_power");
        Assert.Equal(PumpMotor.T0.AddSeconds(10), power.Temporal.Current!.Value.Timestamp);
        Assert.Equal(Math.Sqrt(3) * 400 * 22 * 0.85 / 1000, power.Coupling.MeasuredValue!.Value, 9);
    }

    [Fact]
    public void Kind_IsDerivedFromCouplingOperator()
    {
        var twin = PumpMotor.CreateTwin();

        Assert.Equal(ParameterKind.Primary, twin.GetParameter("current").Kind);
        Assert.Equal(ParameterKind.Secondary, twin.GetParameter("active_power").Kind);
    }

    private static Parameter Primary(string id) =>
        Parameter.Primary(Core(id), AbsoluteMeasure.Instance, Fixation);

    private static Parameter Sum(string id, string left, string right) =>
        Parameter.Secondary(
            Core(id),
            AbsoluteMeasure.Instance,
            Fixation,
            new EvalCoupling([left, right], v => v[left] + v[right], $"{left} + {right}"));

    private static ParameterCore Core(string id) => new(id, id, ParameterType.Real, -100, 100, 0, "ед.");
}
