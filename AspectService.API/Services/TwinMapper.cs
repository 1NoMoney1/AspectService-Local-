using AspectService.API.Contracts;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;
using AspectService.Domain.Model.Qualimetry;
using AspectService.Domain.Model.Temporal;

namespace AspectService.API.Services;

/// <summary>Преобразует комплексную модель в ответы API. Вызывается под блокировкой модели.</summary>
internal static class TwinMapper
{
    public static TwinSummaryResponse ToSummary(ComplexModel model, Freshness? freshness) =>
        new(model.Id, model.Parametric.Name, model.Evaluate(freshness).Status, LastUpdate(model), model.Parametric.Parent?.Id, SubsystemIds(model));

    public static TwinResponse ToTwin(ComplexModel model, Freshness? freshness)
    {
        var quality = model.Evaluate(freshness);
        var byParameter = quality.Parameters.ToDictionary(p => p.ParameterId);

        var aspects = model.Parametric.Aspects
            .Select(aspect => new AspectResponse(
                aspect.Id,
                aspect.Name,
                aspect.Parameters.Select(p => ToParameter(model, aspect, p, byParameter[p.Id])).ToList()))
            .ToList();

        return new TwinResponse(
            model.Id, model.Parametric.Name, quality.Status, LastUpdate(model), model.Parametric.Parent?.Id, SubsystemIds(model), aspects);
    }

    public static ParameterResponse ToParameter(ComplexModel model, Parameter parameter, Freshness? freshness)
    {
        var aspect = model.Parametric.Aspects.First(a => a.Parameters.Contains(parameter));
        return ToParameter(model, aspect, parameter, model.Qualimetric.Evaluate(model.Parametric, parameter, freshness));
    }

    public static TwinQualityResponse ToQuality(ComplexModel model, Freshness? freshness)
    {
        var quality = model.Evaluate(freshness);
        return new TwinQualityResponse(
            quality.TwinId,
            quality.Status,
            quality.Parameters.Select(p => new ParameterQualitySummary(p.ParameterId, p.Status, p.Residual, p.Reason)).ToList(),
            quality.Subsystems.Select(s => new SubsystemQualitySummary(s.TwinId, s.Status)).ToList());
    }

    public static SampleResponse ToSample(ParameterSample sample) => new(sample.Timestamp, sample.Value);

    private static ParameterResponse ToParameter(ComplexModel model, Aspect aspect, Parameter parameter, ParameterQuality quality)
    {
        var core = parameter.Core;
        var coupling = parameter.Coupling;
        var eval = coupling.Operator as EvalCoupling;
        var criterion = model.Qualimetric.Criteria.GetValueOrDefault(parameter.Id);

        return new ParameterResponse(
            parameter.Id,
            core.Name,
            aspect.Id,
            parameter.Kind,
            new CoreResponse(core.Type, core.Min, core.Max, core.Init, core.Dimension),
            new CouplingResponse(
                coupling.ExpertValue,
                coupling.MeasuredValue,
                coupling.Residual,
                coupling.Measure.Unit(core),
                MeasureName(coupling.Measure),
                eval is null ? "sensor" : "eval",
                eval?.Expression,
                eval?.Inputs ?? [],
                parameter.Source is { } source ? SourceResponse.From(source) : null),
            new TemporalResponse(
                parameter.Temporal.Current is { } current ? ToSample(current) : null,
                parameter.Temporal.History.Count,
                parameter.Temporal.Policy.Interval,
                parameter.Temporal.Policy.DeltaMin),
            new ParameterQualityResponse(
                quality.Status,
                quality.Reason,
                criterion is null ? null : new CriterionResponse(criterion.Warning, criterion.Critical, criterion.Direction)));
    }

    private static string MeasureName(IMeasure measure) => measure switch
    {
        AbsoluteMeasure => "absolute",
        RelativeMeasure => "relative",
        _ => measure.GetType().Name,
    };

    private static IReadOnlyList<string> SubsystemIds(ComplexModel model) =>
        model.Subsystems.Select(s => s.Id).ToList();

    private static DateTimeOffset? LastUpdate(ComplexModel model) =>
        model.Parametric.Parameters.Max(p => p.Temporal.LastTimestamp);
}
