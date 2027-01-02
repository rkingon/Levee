using Levee.Testing;
using Microsoft.EntityFrameworkCore;

namespace Levee.Plans.Tests;

[Flag("exports.csv")]
public sealed record CsvExports;

[Flag("search.beta")]
public sealed record BetaSearch;

[Plan("free", Default = true)]
[PlanLimit("lookups", 2)]
[PlanLimit("notes", 1)]
public sealed record Free;

[Plan("pro", Flags = [typeof(CsvExports)])]
[PlanLimit("lookups", 4)]
public sealed record Pro;

/// <summary>A plan that sets no limit: its quotas hold to what they declare.</summary>
[Plan("team", Flags = [typeof(CsvExports)])]
public sealed record Team;

[TenantSettings("branding")]
public sealed record Branding(string Accent = "#0a66c2", int Seats = 5);

[Operation("exports.csv", "member", Summary = "The tenant's notes as CSV.")]
[Gated(typeof(CsvExports))]
public sealed record ExportCsv(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("lookups.run", "member", Summary = "A lookup the tenant's plan limits.")]
[Quota("lookups", By = QuotaBy.Scope, Limit = 3, WindowSeconds = 3600)]
public sealed record Lookup(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.add", "member", Summary = "A note the tenant's plan limits.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
[Quota("notes", By = QuotaBy.Scope, Limit = 2, WindowSeconds = 3600)]
public sealed record AddNote(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("search.run", "member", Summary = "Whether the tenant searches with the beta.")]
public sealed record Search(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Whether the tenant searches with the beta, as <see cref="IFlags"/> reads it.</summary>
[Operation("search.flagged", "member", Summary = "Whether the tenant searches with the beta, by IFlags.")]
public sealed record SearchFlagged(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("plans.mine", "member", Summary = "The tenant's plan.")]
public sealed record MyPlan(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("branding.read", "member", Summary = "The tenant's branding.")]
[Cached(Seconds = 60)]
public sealed record ReadBranding(string Tenant) : IOperation<Branding>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>What a partition's own write that reaches for the platform's rows does: Postgres answers it.</summary>
[Operation("plans.reach", "member", Summary = "A tenant's write reaching its own plan.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReachPlan(string Tenant, string How) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The tenant closed by its own write: its partition ended, the platform's rows of it with it.</summary>
[Operation("tenants.close", "member", Summary = "Closes the tenant.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseTenant(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CloseTenantHandler(IMemberships memberships) : IOperationHandler<CloseTenant, Unit>
{
    public Task<Result<Unit>> HandleAsync(CloseTenant operation, OperationContext context, CancellationToken ct) => memberships.EndAsync(ct);
}

/// <summary>How many of the platform's plan rows the caller's scope reads, whoever's they are.</summary>
[Operation("plans.rows", "member", Summary = "The plan rows the tenant reads.")]
public sealed record PlanRows(string Tenant) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("plans.set", "staff", Platform = true, Summary = "Puts a tenant on a plan.", Errors = ["plans.failed"], Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SetPlan(string Partition, string Plan, bool Fail = false) : IOperation<Unit>;

/// <summary>The platform's operation declaring only a vendor's effect that tries to set a plan: writable, and declaring no write.</summary>
[Operation("plans.set_outside", "staff", Platform = true, Summary = "Tries to put a tenant on a plan, declaring only a vendor's effect.", Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record SetPlanOutside(string Partition, string Plan) : IOperation<string>;

[Operation("flags.set", "staff", Platform = true, Summary = "Sets a tenant's flag.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SetFlag(string Partition, string Flag, bool? On) : IOperation<Unit>;

[Operation("branding.set", "staff", Platform = true, Summary = "Sets a tenant's branding.", Errors = ["branding.failed"], Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SetBranding(string Partition, Branding Branding, bool Fail = false) : IOperation<Unit>;

internal sealed class ExportCsvHandler : IOperationHandler<ExportCsv, string>
{
    public Task<Result<string>> HandleAsync(ExportCsv operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>("id,body");
}

internal sealed class LookupHandler : IOperationHandler<Lookup, int>
{
    public Task<Result<int>> HandleAsync(Lookup operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class AddNoteHandler : IOperationHandler<AddNote, Unit>
{
    public Task<Result<Unit>> HandleAsync(AddNote operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class SearchHandler(IPlans plans) : IOperationHandler<Search, bool>
{
    public async Task<Result<bool>> HandleAsync(Search operation, OperationContext context, CancellationToken ct) => await plans.IsOnAsync<BetaSearch>(ct);
}

internal sealed class SearchFlaggedHandler(IFlags flags) : IOperationHandler<SearchFlagged, bool>
{
    public async Task<Result<bool>> HandleAsync(SearchFlagged operation, OperationContext context, CancellationToken ct) => await flags.IsOnAsync<BetaSearch>(ct);
}

internal sealed class MyPlanHandler(IPlans plans) : IOperationHandler<MyPlan, string>
{
    public async Task<Result<string>> HandleAsync(MyPlan operation, OperationContext context, CancellationToken ct) => (await plans.PlanAsync(ct))!;
}

internal sealed class ReadBrandingHandler(IPlans plans) : IOperationHandler<ReadBranding, Branding>
{
    public async Task<Result<Branding>> HandleAsync(ReadBranding operation, OperationContext context, CancellationToken ct) => await plans.SettingsAsync<Branding>(ct);
}

internal sealed class ReachPlanHandler(PlansDb db, IPlans plans) : IOperationHandler<ReachPlan, int>
{
    public async Task<Result<int>> HandleAsync(ReachPlan operation, OperationContext context, CancellationToken ct)
    {
        switch (operation.How)
        {
            case "port":
                await plans.SetPlanAsync(operation.Tenant, "pro", ct);
                return 1;
            case "insert":
                return await db.Database.ExecuteSqlAsync($"insert into levee_tenant_plan (partition, plan) values ({operation.Tenant}, 'pro')", ct);
            default:
                return await db.Database.ExecuteSqlAsync($"update levee_tenant_plan set plan = 'pro' where partition = {operation.Tenant}", ct);
        }
    }
}

internal sealed class PlanRowsHandler(PlansDb db) : IOperationHandler<PlanRows, long>
{
    public async Task<Result<long>> HandleAsync(PlanRows operation, OperationContext context, CancellationToken ct) =>
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from levee_tenant_plan").SingleAsync(ct);
}

internal sealed class SetPlanHandler(IPlans plans) : IOperationHandler<SetPlan, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SetPlan operation, OperationContext context, CancellationToken ct)
    {
        var set = await plans.SetPlanAsync(operation.Partition, operation.Plan, ct);
        return set.IsSuccess && operation.Fail ? Error.Conflict("plans.failed", "Failed after the plan was set.") : set;
    }
}

internal sealed class SetPlanOutsideHandler(IPlans plans) : IOperationHandler<SetPlanOutside, string>
{
    public async Task<Result<string>> HandleAsync(SetPlanOutside operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            var set = await plans.SetPlanAsync(operation.Partition, operation.Plan, ct);
            return set.IsSuccess ? "allowed" : set.Error;
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }
    }
}

internal sealed class SetFlagHandler(IPlans plans) : IOperationHandler<SetFlag, Unit>
{
    public Task<Result<Unit>> HandleAsync(SetFlag operation, OperationContext context, CancellationToken ct) =>
        plans.SetFlagAsync(operation.Partition, operation.Flag, operation.On, ct);
}

internal sealed class SetBrandingHandler(IPlans plans) : IOperationHandler<SetBranding, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SetBranding operation, OperationContext context, CancellationToken ct)
    {
        await plans.SetSettingsAsync(operation.Partition, operation.Branding, ct);
        return operation.Fail ? Error.Conflict("branding.failed", "Failed after the branding was set.") : Unit.Value;
    }
}

/// <summary>The app's context: it maps nothing of the module's, whose tables are its own schema's.</summary>
public sealed class PlansDb(DbContextOptions<PlansDb> options) : DbContext(options);

public sealed record Member(string Subject, string Tenant) : Principal(Subject), IScopedPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant;
}

public sealed record Staff(string Subject) : Principal(Subject);

[Refuses("access.tenant")]
internal sealed class TenantAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request switch
    {
        { Principal: Staff, Operation.Platform: true } => null,
        { Principal: Member m } when request.Scope.Partition == m.Tenant => null,
        _ => Error.Forbidden("access.tenant", "Not yours."),
    });

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(!operation.Platform);
}

/// <summary>A policy that grants every call and answers no listing: what makes a listing the caller's is someone else's.</summary>
internal sealed class GrantsAll : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);
}

/// <summary>An admission of the app's that tries to write the platform's rows before a platform write's handler runs.</summary>
internal sealed class SettingAdmission(IPlans plans) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is SetFlag { Flag: "from.admission" } set)
        {
            await plans.SetPlanAsync(set.Partition, "pro", ct);
        }
        return null;
    }
}

/// <summary>What the app's own flag service says, by flag and partition; a flag or a partition it doesn't name, null.</summary>
public sealed class AppFlagAnswers
{
    public Dictionary<(string Flag, string Partition), bool> On { get; } = [];

    public bool Throws { get; set; }
}

/// <summary>The app's own flag service beside Levee.Plans: it answers what it names and leaves the rest to the plans.</summary>
internal sealed class AppFlagSource(AppFlagAnswers answers) : IFlagSource
{
    public ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct) => answers.Throws
        ? throw new InvalidOperationException("The flag service's outage.")
        : ValueTask.FromResult(answers.On.TryGetValue((flag, partition), out var on) ? on : (bool?)null);
}
