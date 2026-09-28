using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Tests;

/// <summary>
/// Двигатель насосного агрегата из docs/model.md: параметры, экспертные значения и пороги оценки.
/// </summary>
internal static class PumpMotor
{
    public static readonly DateTimeOffset T0 = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Timer = TimeSpan.FromSeconds(10);

    public static TwinObject CreateTwin(string id = "pump-01")
    {
        var twin = new TwinObject(id, "Двигатель насосного агрегата");
        twin.AddAspect("electrical", "Электрический");
        twin.AddAspect("thermal", "Тепловой");
        twin.AddAspect("mechanical", "Механический");

        twin.AddParameter("electrical",
            Parameter.Primary(Real("voltage", "Напряжение линейное", 0, 460, 0, "В"), RelativeMeasure.Instance, Fixation(2)),
            expertValue: 380);
        twin.AddParameter("electrical",
            Parameter.Primary(Real("current", "Ток фазы", 0, 60, 0, "А"), RelativeMeasure.Instance, Fixation(0.2)),
            expertValue: 22);
        twin.AddParameter("electrical",
            Parameter.Primary(Real("power_factor", "Коэффициент мощности", 0, 1, 0, ""), AbsoluteMeasure.Instance, Fixation(0.01)),
            expertValue: 0.85);
        twin.AddParameter("electrical",
            Parameter.Secondary(
                Real("active_power", "Активная мощность", 0, 40, 0, "кВт"),
                RelativeMeasure.Instance,
                Fixation(0.1),
                new EvalCoupling(
                    ["voltage", "current", "power_factor"],
                    v => Math.Sqrt(3) * v["voltage"] * v["current"] * v["power_factor"] / 1000,
                    "√3·U·I·cosφ / 1000")),
            expertValue: 12.3);

        twin.AddParameter("thermal",
            Parameter.Primary(Real("winding_temperature", "Температура обмотки", -40, 155, 20, "°C"), AbsoluteMeasure.Instance, Fixation(0.5)),
            expertValue: 80);

        twin.AddParameter("mechanical",
            Parameter.Primary(Real("speed", "Частота вращения", 0, 1600, 0, "об/мин"), RelativeMeasure.Instance, Fixation(5)),
            expertValue: 1460);
        twin.AddParameter("mechanical",
            Parameter.Primary(Real("vibration", "Вибрация (СКЗ виброскорости)", 0, 20, 0, "мм/с"), AbsoluteMeasure.Instance, Fixation(0.1)),
            expertValue: 1.8);

        return twin;
    }

    public static QualimetricModel CreateQualimetry() => new(
    [
        new QualityCriterion("voltage", 5, 10),
        new QualityCriterion("current", 10, 20),
        new QualityCriterion("power_factor", 0.05, 0.10),
        new QualityCriterion("active_power", 10, 20),
        new QualityCriterion("winding_temperature", 20, 40, ThresholdDirection.Upper),
        new QualityCriterion("speed", 2, 5),
        new QualityCriterion("vibration", 1.0, 2.7, ThresholdDirection.Upper),
    ]);

    /// <summary>Показания датчиков в номинальном режиме.</summary>
    public static void ApplyNominal(TwinObject twin, DateTimeOffset at)
    {
        twin.ApplyReading("voltage", 380, at);
        twin.ApplyReading("current", 22, at);
        twin.ApplyReading("power_factor", 0.85, at);
        twin.ApplyReading("winding_temperature", 80, at);
        twin.ApplyReading("speed", 1460, at);
        twin.ApplyReading("vibration", 1.8, at);
    }

    private static ParameterCore Real(string id, string name, double min, double max, double init, string dim) =>
        new(id, name, ParameterType.Real, min, max, init, dim);

    private static FixationPolicy Fixation(double deltaMin) => new(Timer, deltaMin);
}
