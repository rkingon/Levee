namespace Levee.Fixtures.Plans;

[Flag("exports.csv")]
public sealed record CsvExports;

public sealed record Unmarked;

[Plan("free", Default = true)]
[PlanLimit("lookups", 2)]
public sealed record Free;

[Plan("also.free", Default = true)]
public sealed record AlsoFree;

[Plan("Pro", Flags = [typeof(Unmarked)])]
[PlanLimit("calls", 5)]
[PlanLimit("missing", 5)]
[PlanLimit("lookups", 0)]
public sealed record Pro;

[TenantSettings("branding")]
public sealed record Branding(string Accent = "#0a66c2", int Seats = 5);

[TenantSettings("seats")]
public sealed record Undefaulted(int Seats);

[TenantSettings("keys")]
public sealed record Keyed([property: Secret] string Key = "");

[Operation("probe.lookup", "member")]
[Quota("lookups", By = QuotaBy.Scope, Limit = 3, WindowSeconds = 60)]
public sealed record Lookup(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.call", "member")]
[Quota("calls", By = QuotaBy.Subject, Limit = 3, WindowSeconds = 60)]
public sealed record Ring(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.export", "member")]
[Gated(typeof(CsvExports))]
public sealed record Export(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.everywhere", "member", Unscoped = true)]
[Gated(typeof(Unmarked))]
public sealed record Everywhere : IOperation<int>;
