using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Tests;

/// <summary>
/// Иерархия объектов: параметры станции вычисляются по параметрам насосов-подсистем,
/// P⁽²⁾ = F_Eval(P⁽¹⁾, P_sub), а оценка станции учитывает оценки подсистем.
/// </summary>
public class SubsystemTests
{
    private static readonly FixationPolicy Fixation = new(TimeSpan.FromSeconds(10), 0.1);

    [Fact]
    public void ParentParameter_IsComputedFromSubsystems()
    {
        var (station, pump1, pump2) = CreateStation();

        PumpMotor.ApplyNominal(pump1.Parametric, PumpMotor.T0);
        var total = station.Parametric.GetParameter("total_power");
        Assert.Null(total.Coupling.MeasuredValue);

        PumpMotor.ApplyNominal(pump2.Parametric, PumpMotor.T0);
        Assert.Equal(2 * NominalPower, total.Coupling.MeasuredValue!.Value, 9);

        // Изменение тока одного насоса через его мощность доходит до станции.
        pump2.Parametric.ApplyReading("current", 25, PumpMotor.T0.AddSeconds(1));
        Assert.Equal(NominalPower + Power(380, 25, 0.85), total.Coupling.MeasuredValue!.Value, 9);
        Assert.Equal(PumpMotor.T0.AddSeconds(1), total.Temporal.Current!.Value.Timestamp);
    }

    [Fact]
    public void ParentResidual_ComparesExpertValueWithSubsystems()
    {
        var (station, pump1, pump2) = CreateStation();
        PumpMotor.ApplyNominal(pump1.Parametric, PumpMotor.T0);
        PumpMotor.ApplyNominal(pump2.Parametric, PumpMotor.T0);

        var total = station.Parametric.GetParameter("total_power");
        Assert.Equal((2 * NominalPower - 24.6) / 24.6 * 100, total.Coupling.Residual!.Value, 9);
    }

    [Fact]
    public void ParentQuality_IncludesSubsystems()
    {
        var (station, pump1, pump2) = CreateStation();
        PumpMotor.ApplyNominal(pump1.Parametric, PumpMotor.T0);
        PumpMotor.ApplyNominal(pump2.Parametric, PumpMotor.T0);
        Assert.Equal(QualityStatus.Normal, station.Evaluate().Status);

        // Перегрев второго насоса не влияет на суммарную мощность, но станция в целом - Critical.
        pump2.Parametric.ApplyReading("winding_temperature", 130, PumpMotor.T0.AddSeconds(1));

        var quality = station.Evaluate();
        Assert.Equal(QualityStatus.Critical, quality.Status);
        Assert.Equal(QualityStatus.Normal, quality.Parameters.Single(p => p.ParameterId == "total_power").Status);
        Assert.Equal(
            new[] { ("pump-01", QualityStatus.Normal), ("pump-02", QualityStatus.Critical) },
            quality.Subsystems.Select(s => (s.TwinId, s.Status)));
    }

    [Fact]
    public void SampleFixed_IsRaisedByParentWhenSubsystemChanges()
    {
        var (station, pump1, pump2) = CreateStation();
        var fixedAtStation = new List<string>();
        station.Parametric.SampleFixed += (parameter, _) => fixedAtStation.Add(parameter.Id);

        PumpMotor.ApplyNominal(pump1.Parametric, PumpMotor.T0);
        PumpMotor.ApplyNominal(pump2.Parametric, PumpMotor.T0);

        Assert.Equal(new[] { "total_power" }, fixedAtStation);
    }

    [Fact]
    public void AddChild_RejectsInvalidHierarchy()
    {
        var parent = new TwinObject("station", "Станция");
        var child = new TwinObject("pump", "Насос");
        parent.AddChild(child);

        Assert.Throws<ArgumentException>(() => new TwinObject("other", "Другая").AddChild(child));
        Assert.Throws<ArgumentException>(() => child.AddChild(parent));
        Assert.Throws<ArgumentException>(() => parent.AddChild(parent));
        Assert.Throws<ArgumentException>(() => parent.AddChild(new TwinObject("pump", "Двойник")));
        Assert.Same(parent, child.Root);
    }

    [Fact]
    public void EvalInput_MustReferenceExistingSubsystemParameter()
    {
        var station = new TwinObject("station", "Станция");
        station.AddAspect("a", "A");
        station.AddChild(PumpMotor.CreateTwin());

        var error = Assert.Throws<ArgumentException>(() => station.AddParameter("a", Sum("x", "pump-01/pressure", "pump-02/active_power")));

        Assert.Contains("pump-01/pressure, pump-02/active_power", error.Message);
    }

    [Fact]
    public void Identifiers_CannotContainSeparator()
    {
        Assert.Throws<ArgumentException>(() => new TwinObject("a/b", "Объект"));

        var twin = new TwinObject("twin", "Объект");
        twin.AddAspect("a", "A");
        Assert.Throws<ArgumentException>(() => twin.AddParameter("a",
            Parameter.Primary(new ParameterCore("x/y", "Параметр", ParameterType.Real, 0, 1, 0, ""), AbsoluteMeasure.Instance, Fixation)));
    }

    [Fact]
    public void ComplexModel_RequiresMatchingSubsystems()
    {
        var parent = new TwinObject("station", "Станция");
        var child = new ComplexModel(PumpMotor.CreateTwin(), PumpMotor.CreateQualimetry());

        // Параметрическая модель насоса не добавлена в станцию.
        Assert.Throws<ArgumentException>(() => new ComplexModel(parent, new QualimetricModel([]), [child]));

        parent.AddChild(child.Parametric);
        Assert.Throws<ArgumentException>(() => new ComplexModel(parent, new QualimetricModel([])));
    }

    private static readonly double NominalPower = Power(380, 22, 0.85);

    private static double Power(double voltage, double current, double powerFactor) =>
        Math.Sqrt(3) * voltage * current * powerFactor / 1000;

    private static (ComplexModel Station, ComplexModel Pump1, ComplexModel Pump2) CreateStation()
    {
        var pump1 = new ComplexModel(PumpMotor.CreateTwin("pump-01"), PumpMotor.CreateQualimetry());
        var pump2 = new ComplexModel(PumpMotor.CreateTwin("pump-02"), PumpMotor.CreateQualimetry());

        var station = new TwinObject("station-01", "Насосная станция");
        station.AddChild(pump1.Parametric);
        station.AddChild(pump2.Parametric);
        station.AddAspect("electrical", "Электрический");
        station.AddParameter("electrical", Sum("total_power", "pump-01/active_power", "pump-02/active_power"), expertValue: 24.6);

        var model = new ComplexModel(
            station,
            new QualimetricModel([new QualityCriterion("total_power", 10, 20)]),
            [pump1, pump2]);
        return (model, pump1, pump2);
    }

    private static Parameter Sum(string id, string left, string right) =>
        Parameter.Secondary(
            new ParameterCore(id, id, ParameterType.Real, 0, 80, 0, "кВт"),
            RelativeMeasure.Instance,
            Fixation,
            new EvalCoupling([left, right], v => v[left] + v[right], $"{left} + {right}"));
}
