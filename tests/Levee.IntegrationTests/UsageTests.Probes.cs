using System.Collections.Concurrent;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// An adapter reporting what its vendor counted, the meter handed to it: declared by <see cref="UsageTests"/>' own Hosts alone,
/// so no other Host of the suite declares a recorded meter, which would ask its database for this release's migration.
/// </summary>
[Port]
public interface IUsageMeter
{
    Task<Result<Unit>> ReportAsync(string meter, decimal quantity, CancellationToken ct);
}

[Adapter]
internal sealed class UsageMeter(IUsage usage) : IUsageMeter
{
    public Task<Result<Unit>> ReportAsync(string meter, decimal quantity, CancellationToken ct) => usage.RecordAsync(meter, quantity, ct);
}

/// <summary>A CLI that runs for minutes, reporting its cost as it ends: from a long step.</summary>
[Port(RunsLong = true)]
public interface IUsageCli
{
    Task<Result<int>> RunAsync(Guid run, string meter, decimal cost, CancellationToken ct);
}

[Adapter]
internal sealed class UsageCli(IUsage usage) : IUsageCli
{
    /// <summary>Each run's hold before it reports, where a test holds one; and that it got there.</summary>
    public static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Reached, TaskCompletionSource Go)> Held = new();

    /// <summary>What a run's report threw, where it threw.</summary>
    public static readonly ConcurrentDictionary<Guid, Exception> Thrown = new();

    public async Task<Result<int>> RunAsync(Guid run, string meter, decimal cost, CancellationToken ct)
    {
        if (Held.TryGetValue(run, out var held))
        {
            held.Reached.TrySetResult();
            await held.Go.Task.WaitAsync(ct);
        }
        try
        {
            var reported = await usage.RecordAsync(meter, cost, ct);
            return reported.IsSuccess ? 1 : reported.Error;
        }
        catch (Exception e)
        {
            Thrown[run] = e;
            throw;
        }
    }
}

[Operation("probe.usage_report", "member")]
public sealed record ReportProbeUsage(string Tenant, string Meter, decimal Quantity) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Writes a note, reports its usage, then refuses: the note goes, the recorded report stays.</summary>
[Operation("probe.usage_then_refuse", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record ReportUsageThenRefuse(string Tenant, Guid Note, decimal Cost) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.usage_report_unscoped", "system", Unscoped = true)]
public sealed record ReportUnscopedUsage(decimal Cost) : IOperation<Unit>;

[Operation("probe.usage_report_across", "system", Platform = true)]
public sealed record ReportUsageAcross(decimal Cost) : IOperation<Unit>;

/// <summary>A report reaching every holder's rows: recorded under no holder, and read only by a call reaching every holder's.</summary>
[Operation("probe.usage_report_every_holder", "member", Holders = Holders.Any)]
public sealed record ReportEveryHoldersUsage(string Tenant, decimal Quantity) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.usage_list", "member")]
public sealed record ListUsage(string Tenant) : IOperation<UsageRead>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's reports, kept: answered again only where nothing it read could change, which a report always can.</summary>
[Operation("probe.usage_list_kept", "member")]
[Cached(Seconds = 60)]
public sealed record ListUsageKept(string Tenant) : IOperation<UsageRead>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.usage_list_every_holder", "member", Holders = Holders.Any)]
public sealed record ListEveryHoldersUsage(string Tenant) : IOperation<UsageRead>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.usage_list_unscoped", "system", Unscoped = true)]
public sealed record ListUnscopedUsage : IOperation<UsageRead>;

[Operation("probe.usage_list_across", "system", Platform = true)]
public sealed record ListEveryUsage : IOperation<UsageRead>;

[Operation("probe.usage_start", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record StartUsageRun(Guid Id, string Tenant, UsageWork Work, decimal Cost) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public enum UsageWork
{
    Step,
    LongStep,
}

/// <summary>A process whose step or long step reports a recorded meter.</summary>
public sealed record UsageRun(Guid Id, string Tenant, UsageWork Work, decimal Cost);

public sealed record UsageRead(IReadOnlyList<UsageRow> Records, IReadOnlyList<UsageSum> Totals, IReadOnlyList<UsageSum> ByHolder);

public sealed record UsageRow(Guid Id, string? Scope, string? Holder, string Meter, string Unit, decimal Quantity, string Operation, string Entry, string Subject,
    string SubjectKind);

public sealed record UsageSum(string? Scope, string? Holder, string Meter, string Unit, decimal Quantity, long Records);

internal sealed class ReportProbeUsageHandler(IUsageMeter meter) : IOperationHandler<ReportProbeUsage, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReportProbeUsage operation, OperationContext context, CancellationToken ct) => meter.ReportAsync(operation.Meter, operation.Quantity, ct);
}

internal sealed class ReportUsageThenRefuseHandler(IUsageMeter meter, INotes notes) : IOperationHandler<ReportUsageThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReportUsageThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From("drafted").Value, context.Now));
        var reported = await meter.ReportAsync("probe.usage.cost", operation.Cost, ct);
        return reported.IsSuccess ? Error.Validation("probe.refused", "No.") : reported.Error;
    }
}

internal sealed class ReportEveryHoldersUsageHandler(IUsageMeter meter) : IOperationHandler<ReportEveryHoldersUsage, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReportEveryHoldersUsage operation, OperationContext context, CancellationToken ct) => meter.ReportAsync("probe.usage.cost", operation.Quantity, ct);
}

internal sealed class ReportUnscopedUsageHandler(IUsageMeter meter) : IOperationHandler<ReportUnscopedUsage, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReportUnscopedUsage operation, OperationContext context, CancellationToken ct) => meter.ReportAsync("probe.usage.cost", operation.Cost, ct);
}

internal sealed class ReportUsageAcrossHandler(IUsageMeter meter) : IOperationHandler<ReportUsageAcross, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReportUsageAcross operation, OperationContext context, CancellationToken ct) => meter.ReportAsync("probe.usage.cost", operation.Cost, ct);
}

internal sealed class ListUsageHandler(IUsageRecords usage) : IOperationHandler<ListUsage, UsageRead>
{
    public Task<Result<UsageRead>> HandleAsync(ListUsage operation, OperationContext context, CancellationToken ct) => Read(usage, ct);

    public static async Task<Result<UsageRead>> Read(IUsageRecords usage, CancellationToken ct)
    {
        var records = await usage.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct);
        var totals = await usage.TotalsAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct);
        var byHolder = await usage.TotalsByHolderAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct);
        return new UsageRead([.. records.Select(r => new UsageRow(r.Id, r.Scope, r.Holder, r.Meter, r.Unit, r.Quantity, r.Operation, r.Entry, r.Subject, r.SubjectKind))],
            [.. totals.Select(Sum)], [.. byHolder.Select(Sum)]);

        static UsageSum Sum(UsageTotal t) => new(t.Scope, t.Holder, t.Meter, t.Unit, t.Quantity, t.Records);
    }
}

internal sealed class ListUsageKeptHandler(IUsageRecords usage) : IOperationHandler<ListUsageKept, UsageRead>
{
    public Task<Result<UsageRead>> HandleAsync(ListUsageKept operation, OperationContext context, CancellationToken ct) => ListUsageHandler.Read(usage, ct);
}

internal sealed class ListEveryHoldersUsageHandler(IUsageRecords usage) : IOperationHandler<ListEveryHoldersUsage, UsageRead>
{
    public Task<Result<UsageRead>> HandleAsync(ListEveryHoldersUsage operation, OperationContext context, CancellationToken ct) => ListUsageHandler.Read(usage, ct);
}

internal sealed class ListUnscopedUsageHandler(IUsageRecords usage) : IOperationHandler<ListUnscopedUsage, UsageRead>
{
    public Task<Result<UsageRead>> HandleAsync(ListUnscopedUsage operation, OperationContext context, CancellationToken ct) => ListUsageHandler.Read(usage, ct);
}

internal sealed class ListEveryUsageHandler(IUsageRecords usage) : IOperationHandler<ListEveryUsage, UsageRead>
{
    public Task<Result<UsageRead>> HandleAsync(ListEveryUsage operation, OperationContext context, CancellationToken ct) => ListUsageHandler.Read(usage, ct);
}

internal sealed class StartUsageRunHandler(IJobs jobs) : IOperationHandler<StartUsageRun, long>
{
    public async Task<Result<long>> HandleAsync(StartUsageRun operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new UsageRun(operation.Id, operation.Tenant, operation.Work, operation.Cost), new JobOptions(MaxAttempts: 1), ct)).JobId;
}

internal sealed class UsageRunProcess(IUsageMeter meter) : IProcess<UsageRun>
{
    public async Task RunAsync(UsageRun input, ProcessContext context, CancellationToken ct)
    {
        var reported = input.Work == UsageWork.Step
            ? await context.StepAsync("report", async t => (await meter.ReportAsync("probe.usage.cost", input.Cost, t)).Map(_ => 1), ct)
            : await context.LongStepAsync<IUsageCli, int>("run", (cli, t) => cli.RunAsync(input.Id, "probe.usage.cost", input.Cost, t), ct);
        if (!reported.IsSuccess)
        {
            throw new InvalidOperationException($"{reported.Error.Code}: {reported.Error.Message}");
        }
    }
}
