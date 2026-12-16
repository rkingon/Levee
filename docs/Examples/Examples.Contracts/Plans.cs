using Levee;

namespace Examples.Contracts;

// begin-snippet: plan-declarations
// What a partition may be on, beside the operations each is for: a flag, the plans that turn it on, and a quota's limit on each.
[Flag("exports.csv")]
public sealed record CsvExports;

[Plan("free", Default = true)]
public sealed record Free;

// begin-snippet: plan-limit
[Plan("pro", Flags = [typeof(CsvExports)])]
[PlanLimit("invitations", 500)] // in place of members.invite's own 50 a day, for each tenant on pro
public sealed record Pro;
// end-snippet
// end-snippet

// begin-snippet: gated-operation
// Refused flag.off, and left out of the tenant's GET /ops and tools/list, wherever CsvExports is off for its partition.
[Operation("notes.export_csv", "member", Summary = "The tenant's notes as CSV.")]
[Gated(typeof(CsvExports))]
public sealed record ExportNotes(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: tenant-settings
// What the platform decides for each tenant beyond its plan: every member defaulted, which a tenant the platform set nothing for reads.
[TenantSettings("retention")]
public sealed record Retention(int Days = 30);
// end-snippet

[Operation("tenants.plan", "member", Summary = "What the tenant is on: its plan, whether it exports, how long it keeps notes.")]
public sealed record TenantPlan(string Tenant) : IOperation<TenantPlanView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record TenantPlanView(string? Plan, bool Exports, int RetentionDays);

// begin-snippet: set-plan-contract
// The platform's own write, which the access policy grants its staff: no tenant's write changes what it's on.
[Operation("tenants.set_plan", "platform-admin", Summary = "Puts a tenant on a plan.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record SetTenantPlan(string Tenant, string Plan) : IOperation<Unit>;
// end-snippet

[Operation("tenants.set_flag", "platform-admin", Summary = "Turns a flag on or off for a tenant, or back to its plan's.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SetTenantFlag(string Tenant, string Flag, bool? On) : IOperation<Unit>;

[Operation("tenants.set_retention", "platform-admin", Summary = "Sets how long a tenant keeps its notes.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SetRetention(string Tenant, Retention Retention) : IOperation<Unit>;
