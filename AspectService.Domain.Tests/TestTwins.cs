using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Temporal;

namespace AspectService.Domain.Tests;

/// <summary>Минимальные объекты для проверки отдельных механизмов модели.</summary>
internal static class TestTwins
{
    public const string ParameterId = "p";

    /// <summary>Объект с одним первичным параметром «p» в аспекте «a».</summary>
    public static TwinObject Single(
        FixationPolicy? fixation = null,
        IMeasure? measure = null,
        ParameterType type = ParameterType.Real,
        double min = -100,
        double max = 100,
        double? expertValue = null)
    {
        var twin = new TwinObject("twin", "Тестовый объект");
        twin.AddAspect("a", "Аспект");
        twin.AddParameter("a",
            Parameter.Primary(
                new ParameterCore(ParameterId, "Параметр", type, min, max, 0, "ед."),
                measure ?? AbsoluteMeasure.Instance,
                fixation ?? new FixationPolicy(null, 0.5)),
            expertValue);
        return twin;
    }

    public static DateTimeOffset At(double seconds) => PumpMotor.T0.AddSeconds(seconds);
}
