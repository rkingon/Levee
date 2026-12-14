using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.Plans;

/// <summary>What the platform decided for one partition: the plan it's on and the flags it set there.</summary>
internal sealed record PartitionPlan(DeclaredPlan? Plan, IReadOnlyDictionary<string, bool> Flags)
{
    public bool IsOn(string flag) => Flags.TryGetValue(flag, out var on) ? on : Plan?.Flags.Contains(flag) == true;
}

/// <summary>
/// Reads a partition's plan and flags on the operation's own context, so in its transaction and under its scope's policy: a
/// partition reads its own and none other. Once per partition per operation, both in one statement.
/// </summary>
internal sealed class PlanReader(DbContext db, PlanDeclarations declared)
{
    private readonly Dictionary<string, PartitionPlan> _read = new(StringComparer.Ordinal);

    public string Schema => db.LeveeSchemaName();

    public async Task<PartitionPlan> ReadAsync(string partition, CancellationToken ct)
    {
        if (_read.TryGetValue(partition, out var read))
        {
            return read;
        }
        var rows = await db.Database.SqlQuery<Row>(FormattableStringFactory.Create(
            $$"""
            select 'plan' as "Kind", plan as "Name", null::boolean as "Enabled" from {{Schema}}.{{PlansSchema.Plan}} where partition = {0}
            union all
            select 'flag', flag, enabled from {{Schema}}.{{PlansSchema.Flag}} where partition = {0}
            """, partition)).ToListAsync(ct);
        var plan = rows.FirstOrDefault(r => r.Kind == "plan") is { } row
            ? declared.Plan(row.Name) ?? throw new InvalidOperationException(PlansChecks.StoredPlanUndeclared.Format(partition, row.Name))
            : declared.Default;
        return _read[partition] = new(plan, rows.Where(r => r.Kind == "flag").ToDictionary(r => r.Name, r => r.Enabled!.Value, StringComparer.Ordinal));
    }

    /// <summary>What this operation read of <paramref name="partition"/> is no longer what it holds.</summary>
    public void Changed(string partition) => _read.Remove(partition);

    private sealed class Row
    {
        public string Kind { get; init; } = "";
        public string Name { get; init; } = "";
        public bool? Enabled { get; init; }
    }
}

/// <summary>
/// <see cref="IPlans"/> over the module's tables: a partition's reads from its operations, the platform's writes from its
/// writes' handlers, each in the operation's own transaction.
/// </summary>
internal sealed class TenantPlans(DbContext db, PlanReader reader, PlanDeclarations declared, CurrentOperation current) : IPlans
{
    public async Task<string?> PlanAsync(CancellationToken ct) => (await reader.ReadAsync(Partition(nameof(PlanAsync)), ct)).Plan?.Name;

    public async Task<bool> IsOnAsync<TFlag>(CancellationToken ct)
    {
        var flag = declared.Flag(typeof(TFlag));
        return (await reader.ReadAsync(Partition(nameof(IsOnAsync)), ct)).IsOn(flag);
    }

    public async Task<TSettings> SettingsAsync<TSettings>(CancellationToken ct)
    {
        var name = declared.Settings(typeof(TSettings));
        var partition = Partition(nameof(SettingsAsync));
        var kept = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select value::text as \"Value\" from {reader.Schema}.{PlansSchema.Settings} where partition = {{0}} and name = {{1}}", partition, name))
            .SingleOrDefaultAsync(ct);
        TSettings? read;
        try
        {
            read = JsonSerializer.Deserialize<TSettings>(kept ?? "{}", LeveeJson.Options);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new InvalidOperationException(PlansChecks.SettingsUnread.Format(partition, name, typeof(TSettings).Name, e.GetType().Name), e);
        }
        // A kept JSON null reads as no record at all: never handed on for a handler to fill in its own.
        return read ?? throw new InvalidOperationException(PlansChecks.SettingsUnread.Format(partition, name, typeof(TSettings).Name, "null"));
    }

    public async Task<Result<Unit>> SetPlanAsync(string partition, string plan, CancellationToken ct)
    {
        Platform(nameof(SetPlanAsync), partition);
        ArgumentNullException.ThrowIfNull(plan);
        if (declared.Plan(plan) is null)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"No plan is named {plan}.");
        }
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"insert into {reader.Schema}.{PlansSchema.Plan} (partition, plan) values ({{0}}, {{1}}) on conflict (partition) do update set plan = excluded.plan", partition, plan), ct);
        reader.Changed(partition);
        return Unit.Value;
    }

    public async Task<Result<Unit>> SetFlagAsync(string partition, string flag, bool? on, CancellationToken ct)
    {
        Platform(nameof(SetFlagAsync), partition);
        ArgumentNullException.ThrowIfNull(flag);
        if (!declared.IsFlag(flag))
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"No flag is named {flag}.");
        }
        if (on is { } enabled)
        {
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"insert into {reader.Schema}.{PlansSchema.Flag} (partition, flag, enabled) values ({{0}}, {{1}}, {{2}}) on conflict (partition, flag) do update set enabled = excluded.enabled", partition, flag, enabled), ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"delete from {reader.Schema}.{PlansSchema.Flag} where partition = {{0}} and flag = {{1}}", partition, flag), ct);
        }
        reader.Changed(partition);
        return Unit.Value;
    }

    public async Task SetSettingsAsync<TSettings>(string partition, TSettings settings, CancellationToken ct)
    {
        Platform(nameof(SetSettingsAsync), partition);
        ArgumentNullException.ThrowIfNull(settings);
        var name = declared.Settings(typeof(TSettings));
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"insert into {reader.Schema}.{PlansSchema.Settings} (partition, name, value) values ({{0}}, {{1}}, {{2}}::jsonb) on conflict (partition, name) do update set value = excluded.value", partition, name, JsonSerializer.Serialize(settings, LeveeJson.Options)), ct);
    }

    /// <summary>The partition of the operation running, from its handler or one of its admissions; else a throw saying where to call it.</summary>
    private string Partition(string what) =>
        current.Context is not { } context ? throw new InvalidOperationException(PlansChecks.OutsidePartition.Format(what, "outside an operation"))
        : context.Scope.Partition ?? throw new InvalidOperationException(PlansChecks.OutsidePartition.Format(what, $"from {context.Descriptor.Name}, which runs in no partition"));

    /// <summary>Holds a write to the handler of a platform write, never one of its admissions, and the partition it names to one.</summary>
    private void Platform(string what, string partition)
    {
        var where = AmbientOperation.Current is not OperationContext running || !ReferenceEquals(running, current.Context) ? "outside a handler"
            : !running.Scope.Platform ? $"from {running.Descriptor.Name}, which isn't the platform's"
            : running.Scope.ReadOnly ? $"from {running.Descriptor.Name}, a read, which commits nothing"
            : null;
        if (where is not null)
        {
            throw new InvalidOperationException(PlansChecks.OutsidePlatformWrite.Format(what, where));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        if (partition.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException($"A partition is what's before a scope key's first ':', so it holds none: '{partition}'.", nameof(partition));
        }
    }
}

/// <summary>An operation behind a flag, refused before its handler where the flag is off for its partition, and left out of that partition's listings.</summary>
internal sealed class GatedAdmission(PlanReader reader, PlanDeclarations declared) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (context.Descriptor.Get<GatedAttribute>() is not { } gated)
        {
            return null;
        }
        var flag = declared.Flag(gated.Flag);
        // The start refuses a gate outside a partition; were one reached, it's off, never open.
        return context.Scope.Partition is { } partition && (await reader.ReadAsync(partition, ct)).IsOn(flag)
            ? null
            : Error.Forbidden(LeveeErrors.FlagOff, $"{context.Descriptor.Name} is behind the flag {flag}, which is off for this tenant.");
    }

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        // A listing in no partition can't say whose flag: each call there is still judged as it's sent.
        if (context.Scope.Partition is not { } partition || !operations.Any(o => o.Get<GatedAttribute>() is not null))
        {
            return operations;
        }
        var read = await reader.ReadAsync(partition, ct);
        return operations.Where(o => o.Get<GatedAttribute>() is not { } gated || read.IsOn(declared.Flag(gated.Flag)));
    }
}

/// <summary>A quota counted by scope held to its partition's plan's limit, where the plan sets one.</summary>
internal sealed class PlanLimits(PlanReader reader) : IQuotaLimits
{
    public async ValueTask<int?> LimitAsync(QuotaAttribute quota, OperationContext context, CancellationToken ct)
    {
        // Read whether or not any plan limits now: a partition kept on a plan no longer declared fails, never falls back.
        if (quota.By != QuotaBy.Scope || context.Scope.Partition is not { } partition)
        {
            return null;
        }
        return (await reader.ReadAsync(partition, ct)).Plan?.Limits.TryGetValue(quota.Name, out var limit) == true ? limit : null;
    }
}

/// <summary>
/// The module's part of the database held to what it installs (each table read by its partition alone and written by the
/// platform alone), with the isolation check; and the app's plans, flags and settings declared as they can be read, at start.
/// </summary>
internal sealed class PlansCheck(PlanDeclarations declared) : IModuleCheck
{
    public async Task<IReadOnlyList<string>> IsolationAsync(DbContext db, CancellationToken ct)
    {
        List<string> problems = [];
        foreach (var table in PlansSchema.Tables)
        {
            var relation = $"{db.LeveeSchemaName()}.{table}";
            var (isolation, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct);
            if (isolation is not { Level: RootLevel.Partition, Column: "partition", OnlyPlatformWrites: true })
            {
                problems.Add(PlansChecks.Unisolated.Format(relation, isolation is null ? problem : "it isn't read by its partition alone and written by the platform alone"));
            }
        }
        return problems;
    }

    public Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct) => Task.FromResult(declared.Problems);
}
