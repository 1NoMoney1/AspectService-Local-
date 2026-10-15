namespace AspectService.Domain.Model.Temporal;

/// <summary>Значение параметра V(t) в момент времени t.</summary>
public readonly record struct ParameterSample(DateTimeOffset Timestamp, double Value);
