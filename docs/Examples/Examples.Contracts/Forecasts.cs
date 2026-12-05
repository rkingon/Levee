using Levee;

namespace Examples.Contracts;

/// <summary>A household's forecast: its savings in ten years, what it was computed from, and whether that's still the household.</summary>
public sealed record ForecastView(decimal InTenYears, int InputsVersion, bool Quick, bool Stale);

[Operation("households.revise", "member", Summary = "Changes a household's savings, and answers its forecast at once.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["household.missing"])]
public sealed record ReviseHousehold(Guid Household, string Tenant, decimal MonthlySavings, decimal Savings) : IOperation<ForecastView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("households.forecast", "member", Summary = "A household's latest forecast, marked stale if it's no longer the household's.",
    Errors = ["household.missing", "forecast.none"])]
public sealed record CurrentForecast(Guid Household, string Tenant) : IOperation<ForecastView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
