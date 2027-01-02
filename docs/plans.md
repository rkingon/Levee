# Plans, flags and settings per tenant

## Levee decides

What the platform decides for a tenant (the plan it's on, the features that turns on, the limits it allows, the settings
it's given) is the platform's to write and the tenant's to read: Postgres holds both halves, so no tenant's write raises
its own plan, whatever code it runs. Each is a record the app declares and names by its type, never a string a handler
improvises, and it's read in the operation's own transaction, so a check and the write it guards see one snapshot.

## You write

A reference to `Levee.Plans`, from the Adapter project that declares the app's context, as every module of Levee's own
with tables is ([A module of Levee's own](modules.md#a-module-of-levees-own)):

```xml
<PackageReference Include="Levee.Plans" />
```

Its plans and flags in Contracts, beside the operations they're for:

<!-- snippet: plan-declarations -->
```csharp
// What a partition may be on, beside the operations each is for: a flag, the plans that turn it on, and a quota's limit on each.
[Flag("exports.csv")]
public sealed record CsvExports;

[Plan("free", Default = true)]
public sealed record Free;

[Plan("pro", Flags = [typeof(CsvExports)])]
[PlanLimit("invitations", 500)] // in place of members.invite's own 50 a day, for each tenant on pro
public sealed record Pro;
```
<!-- end-snippet -->

And the platform's own write that puts a tenant on one, which the access policy grants its staff:

<!-- snippet: set-plan-contract -->
```csharp
// The platform's own write, which the access policy grants its staff: no tenant's write changes what it's on.
[Operation("tenants.set_plan", "platform-admin", Summary = "Puts a tenant on a plan.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record SetTenantPlan(string Tenant, string Plan) : IOperation<Unit>;
```
<!-- end-snippet -->

<!-- snippet: set-plan-handler -->
```csharp
// From the platform's write alone: a plan no [Plan] declares is input.invalid, and it commits with the write.
internal sealed class SetTenantPlanHandler(IPlans plans) : IOperationHandler<SetTenantPlan, Unit>
{
    public Task<Result<Unit>> HandleAsync(SetTenantPlan operation, OperationContext context, CancellationToken ct) =>
        plans.SetPlanAsync(operation.Tenant, operation.Plan, ct);
}
```
<!-- end-snippet -->

The Tool's `LeveeSchema.Modules(LeveeComposition.Modules)` installs its tables on the next deploy, and a pipeline test's
fixture installs them with `Modules = LeveeComposition.Modules`.

## A tenant's plan

A plan is a `[Plan("<name>")]` record; one is the `Default`, the plan of every partition the platform set none for. A
platform write puts a partition on another with `IPlans.SetPlanAsync(partition, plan, ct)`, by the name an operator
picked (a name no `[Plan]` declares is `input.invalid`); any operation in the partition, in any of its subscopes, reads
it with `PlanAsync(ct)`. What a plan turns on and allows is on its record, so nothing outside it branches on a plan's
name:

<!-- snippet: plan-reads -->
```csharp
// What the platform decided for the tenant, read in this operation's own transaction: its plan, a flag, its settings.
internal sealed class TenantPlanHandler(IPlans plans, IFlags flags) : IOperationHandler<TenantPlan, TenantPlanView>
{
    public async Task<Result<TenantPlanView>> HandleAsync(TenantPlan operation, OperationContext context, CancellationToken ct) =>
        new TenantPlanView(await plans.PlanAsync(ct), await flags.IsOnAsync<CsvExports>(ct), (await plans.SettingsAsync<Retention>(ct)).Days);
}
```
<!-- end-snippet -->

Set a partition's plan after its founding write: a founding takes a partition none of the platform's rows name, and a
plan set first is one ([A person founds a tenant](decisions/a-person-founds-a-tenant.md)). A partition kept on a plan no
`[Plan]` declares any longer fails whatever reads its plan, naming it, until the platform puts it on one: `IPlans`' plan
and flag reads, an operation behind a flag, a quota counted by scope, and a listing that holds an operation behind a
flag. What it allows is unknown, so nothing guesses.
An operation that reads none of these runs, and its settings, which are the partition's and not its plan's, still read.
A partition ended ([A partition ended](security.md#a-partition-ended)) takes its plan, flags and settings with it, and the
platform sets none for it after (`scope.ended`).

**Held:** `levee_tenant_plan` is read by its partition alone and written by a platform operation alone, by Postgres's
policy ([Read by a partition, written by the platform](postgres.md#read-by-a-partition-written-by-the-platform)); the
Host's start refuses it under any other, and plans declared with no `Default`, two, or one name twice
([startup checks](reference/startup-checks.md#plans)); `IPlans`' writes throw outside a platform write's handler;
a plan is a public sealed record beside the operations
([LEVEE240](rules.md#levee240-a-plan-a-flag-and-a-tenants-settings-are-declared-records)). **You decide:** the plans,
their names, the default, and who may send the platform's write.

## A flag

A flag is a `[Flag("<name>")]` record, on for a partition where its plan turns it on (`Flags = [typeof(...)]`), unless
the platform set it otherwise there with `IPlans.SetFlagAsync(partition, flag, on, ct)` (`null` gives it back to the
plan). An operation behind one is `[Gated(typeof(...))]`: where the flag is off, it's refused `flag.off` before its
handler and left out of that partition's listings (`GET /ops`, MCP's `tools/list`):

<!-- snippet: gated-operation -->
```csharp
// Refused flag.off, and left out of the tenant's GET /ops and tools/list, wherever CsvExports is off for its partition.
[Operation("notes.export_csv", "member", Summary = "The tenant's notes as CSV.")]
[Gated(typeof(CsvExports))]
public sealed record ExportNotes(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

A handler that only varies asks `await flags.IsOnAsync<CsvExports>(ct)` (`IFlags`, answered as the gate is;
`IPlans.IsOnAsync` answers it too). A listing in no partition (an unscoped caller's) shows a gated operation: each call is
still judged where it's sent.

**Held:** `IsOnAsync`, `[Gated]` and a plan's `Flags` name a `[Flag]` record by its type
([LEVEE240](rules.md#levee240-a-plan-a-flag-and-a-tenants-settings-are-declared-records)); the gate is Levee's
`IAdmission`, asked in the operation's transaction; a gate on an operation that runs in no partition, or in a Host where
neither `Levee.Plans` nor [the app's own flag service](#a-flag-from-the-apps-own-flag-service) answers it, refuses the
start ([startup checks](reference/startup-checks.md#plans)), so a gate is never open by omission; `levee_tenant_flag`
is held as the plan's table is. **You decide:** the flags, which plans turn each on, and which tenants the platform sets
apart.

## A flag from the app's own flag service

Where the app already runs a flag service (Microsoft.FeatureManagement, OpenFeature, its own), it answers Levee's flags
through one `IFlagSource`, registered where the app's composition registers its admissions, so every process that
dispatches has it. Asked a flag's `[Flag]` name and the partition of the call or the listing, it answers on, off, or
null: not its to say.

<!-- snippet: flag-source -->
```csharp
// The app's own flag service (here its configuration, Rollouts:<flag> naming the tenants it's on for; FeatureManagement's
// IFeatureManager or OpenFeature's client fits the same way): a flag it names it decides, one it doesn't it leaves to Levee.Plans.
internal sealed class RolloutFlags(IReadOnlyDictionary<string, string[]> rollouts) : IFlagSource
{
    public ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct) =>
        ValueTask.FromResult(rollouts.TryGetValue(flag, out var tenants) ? tenants.Contains(partition, StringComparer.Ordinal) : (bool?)null);
}

public static class FlagComposition
{
    public static IServiceCollection AddRolloutFlags(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IFlagSource>(new RolloutFlags(configuration.GetSection("Rollouts").GetChildren()
            .ToDictionary(c => c.Key, c => (c.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal)));
}
```
<!-- end-snippet -->

What it answers is the flag's answer everywhere: `[Gated]` admits, refuses `flag.off` and lists by it, and `IFlags`
reads it. Where it answers null, `Levee.Plans` answers (the platform's setting for the partition, else its plan's
`Flags`), so a plan's entitlements and the app's rollouts sit side by side; without `Levee.Plans`, null is off. A plan's
`Flags` and `SetFlagAsync` hold only where the source answers null. An app with no plans needs no `Levee.Plans` for its
flags: the source alone answers its gates, and `IFlags` builds without it (`IPlans` doesn't). A `[PlanLimit]` still
needs `Levee.Plans`.

**Held:** the source is asked as a check is (LEVEE117 holds what it takes, and it sends, writes or calls nothing for
the call); one that throws fails the call or the listing, never falls back to `Levee.Plans` or opens the gate; it's asked
again at each decision (a gate, a handler's read, a stream's recheck), so what it changes holds from the next one; a
listing asks it once per flag, and a listing in no partition doesn't ask it. Where it answers without `Levee.Plans`, how
the flags and gates are declared is held as `Levee.Plans` holds it ([startup checks](reference/startup-checks.md#plans)).
**You decide:** the flag service, which flags it answers, and for which tenants. Moving a flag to it across replicas,
have it answer null (or what `Levee.Plans` answers) until every process that dispatches has it.

## A quota's limit per plan

A `[PlanLimit("<quota>", <limit>)]` on a plan holds every partition on it to that limit, up or down, in place of the
one the quota declares; a plan that names none leaves the declared `Limit`:

<!-- snippet: plan-limit -->
```csharp
[Plan("pro", Flags = [typeof(CsvExports)])]
[PlanLimit("invitations", 500)] // in place of members.invite's own 50 a day, for each tenant on pro
public sealed record Pro;
```
<!-- end-snippet -->

Only for a quota counted `By = QuotaBy.Scope`, which a partition's plan decides; each scope, each subscope too, keeps
its own count, as it always has. Levee still counts it where it always does, after the admissions, in a write's own transaction, before a
read's kept answer ([A quota](operations.md#a-quota)): the plan supplies the limit, read in the call's transaction, and
the message of `quota.exceeded` says it.

**Held:** a limit naming a quota no operation declares, one counted by anything but scope, or one under 1 refuses the
start, and so does a plan with a limit in a Host that doesn't compose `Levee.Plans`
([startup checks](reference/startup-checks.md#plans)); a limit that can't be read refuses the call, whatever the
quota lets through uncounted. **You decide:** each plan's limits.

## A tenant's settings

What the platform decides for a tenant beyond its plan (how long it keeps its history, how many seats it was sold) is a
`[TenantSettings("<name>")]` record, every member defaulted: what a tenant the platform set nothing for reads.

<!-- snippet: tenant-settings -->
```csharp
// What the platform decides for each tenant beyond its plan: every member defaulted, which a tenant the platform set nothing for reads.
[TenantSettings("retention")]
public sealed record Retention(int Days = 30);
```
<!-- end-snippet -->

The partition's operations read them with `await plans.SettingsAsync<Retention>(ct)`; a platform write sets them with
`plans.SetSettingsAsync(partition, value, ct)`. They aren't a deployment's settings
([Settings](shape.md#settings), read from configuration), nor what a tenant decides for itself, which is its own
aggregate under its partition's isolation ([A module's tables](postgres.md#a-modules-tables)).

**Held:** `levee_tenant_settings` is held as the plan's table is; a record with a member that has no default, or a
`[Secret]`, refuses the start; one kept that no longer reads as its record fails the operation, naming it
([run-time checks](reference/run-time-checks.md#plans)); `SettingsAsync` and `SetSettingsAsync` name a `[TenantSettings]`
record ([LEVEE240](rules.md#levee240-a-plan-a-flag-and-a-tenants-settings-are-declared-records)). **You decide:** the
records, their defaults, and who may set them.

## What holds it

- **The platform writes, the partition reads:** each table is under the policy `EnableScopePartitionReadOnly` writes, which the Host's
  start holds it to with the isolation check; a partition's own insert is `scope.violation`, its update changes nothing.
- **Declared, never improvised:** [LEVEE240](rules.md#levee240-a-plan-a-flag-and-a-tenants-settings-are-declared-records)
  holds every name to a public sealed record in a project that declares an operation, so the Host finds each where it
  finds the operations.
- **Never open by omission:** a gate nothing answers, or a plan's limit in a Host that doesn't compose `Levee.Plans`,
  refuses the start; `IPlans` there throws, with the reference to add; a flag no source answers is off.
- **The pipeline's guarantees stay the pipeline's:** the gate is an admission, the limit is the quota's, counted where
  Levee counts it.

## Your choice

Which plans, flags and settings the app has, and who sends the platform's writes: its access policy, as any operation's.
A check of the app's own on a plan or a flag is an `IAdmission` of its own reading `IPlans`, asked beside the module's.

## Not here

- [A quota's limit changed at run time, per client](decisions/a-quotas-limit-changed-at-run-time.md): a client's limit is
  still the app's policy; a plan's is built ([plans, flags and settings per tenant](decisions/a-tenants-plan-its-flags-its-limits-and-its-settings.md)).
