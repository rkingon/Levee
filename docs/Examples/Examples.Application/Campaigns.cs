using System.Diagnostics.CodeAnalysis;
using Examples.Contracts;
using Examples.Domain;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

public interface ICampaigns : IRepository<Campaign>
{
    void Add(Campaign campaign);

    Task<Campaign?> FindAsync(CampaignId id, CancellationToken ct);

    /// <summary>The fingerprint of the campaign's inputs, as the store holds them at the version it was loaded at.</summary>
    Task<string> InputsOfAsync(Campaign campaign, CancellationToken ct);
}

/// <summary>What an estimate was computed from: the campaign's inputs, and the engine and policy that computed it.</summary>
public sealed record EstimateFingerprint(string Inputs, int Engine, int Policy);

/// <summary>An estimate as it was appended: what it was computed from, and whether it was the quick one.</summary>
public sealed record Estimate(EstimateFingerprint Fingerprint, decimal Cost, bool Quick);

public sealed record StaleCampaign(CampaignId Id, string Tenant);

/// <summary>A campaign's estimates, appended and never changed: the table refuses an update or a delete.</summary>
[Port]
public interface IEstimates
{
    /// <summary>Once per fingerprint and kind: appended again, it changes nothing.</summary>
    Task AppendAsync(CampaignId campaign, string tenant, EstimateFingerprint fingerprint, decimal cost, bool quick, CancellationToken ct);

    /// <summary>
    /// The campaign's estimate of <paramref name="inputs"/> by this engine and policy, a full one before a quick one; failing that, its
    /// newest, of other inputs or by another engine; null when it has none.
    /// </summary>
    Task<Estimate?> LatestAsync(CampaignId campaign, string inputs, CancellationToken ct);

    /// <summary>Campaigns past <paramref name="after"/>, by id, with no full estimate by this engine and policy.</summary>
    Task<IReadOnlyList<StaleCampaign>> StaleAsync(Guid after, int engine, int policy, int take, CancellationToken ct);
}

/// <summary>The app's estimate: how it's computed, and which version of it and of its assumptions an estimate was made by.</summary>
public static class EstimateEngine
{
    /// <summary>Raised when the computation changes: every estimate stamped with an older one is stale.</summary>
    public const int Version = 4;

    /// <summary>The assumptions it computes with (a growth rate), versioned apart from the code.</summary>
    public const int Policy = 2;

    public const int Periods = 120;

    private const decimal Growth = 0.004m;

    public static EstimateFingerprint Fingerprint(string inputs) => new(inputs, Version, Policy);

    /// <summary>The estimate a write can afford: the allowance and its rate over every period, with no growth.</summary>
    public static decimal Quick(decimal rate, decimal allowance) => allowance + (rate * Periods);

    public static decimal Period(decimal cost, decimal rate) => (cost * (1 + Growth)) + rate;
}

// begin-snippet: derived-process
// What it's for is in its input, the inputs' fingerprint and the engine and policy that asked: Unique skips only a recompute
// of the same inputs by the same engine, never a newer one queued behind an older one still running, nor a new engine's
// backfill. A backfill asks for whatever the inputs are now (null).
internal sealed record EstimateDue(Guid Campaign, string Tenant, string? Inputs, int Engine, int Policy);

// The value with the engine and policy that computed it, recorded together and published under them, never the node's
// constants: a value is stamped only with the fingerprint that computed it.
internal sealed record ComputedEstimate(decimal Cost, int Engine, int Policy);

internal sealed class EstimateCampaign : IProcess<EstimateDue>
{
    public async Task RunAsync(EstimateDue due, ProcessContext context, CancellationToken ct)
    {
        // A node of another deploy than the one that asked, mid-rollout: one behind it leaves the run to a node of the new
        // deploy; one past it stops, since its own deploy's writes and backfill ask for its engine.
        var asked = (due.Engine, due.Policy).CompareTo((EstimateEngine.Version, EstimateEngine.Policy));
        if (asked > 0)
        {
            context.Snooze(TimeSpan.FromMinutes(1));
        }
        if (asked < 0)
        {
            return;
        }
        // The campaign with its version and its inputs' fingerprint: what the estimate is computed from, and what it's held to.
        var read = await context.StepAsync("read the campaign", t => context.SendAsync(new ReadCampaign(due.Campaign, due.Tenant), t), ct);
        if (!read.IsSuccess)
        {
            Fail(read.Error, context);
        }
        var campaign = read.Value;
        if (due.Inputs is { } inputs && campaign.Inputs != inputs)
        {
            return; // a newer write changed the inputs, and started a recompute of its own
        }
        var estimate = await context.StepAsync("compute the estimate", async t =>
        {
            var cost = campaign.Allowance;
            for (var period = 1; period <= EstimateEngine.Periods; period++)
            {
                // Minutes of arithmetic that sends nothing: the queue is told the run is alive, so it isn't rescued.
                if (period % 12 == 0)
                {
                    await context.HeartbeatAsync(t);
                }
                cost = EstimateEngine.Period(cost, campaign.Rate);
            }
            return Result<ComputedEstimate>.Success(new ComputedEstimate(decimal.Round(cost, 2), EstimateEngine.Version, EstimateEngine.Policy));
        }, ct);
        if (!estimate.IsSuccess)
        {
            Fail(estimate.Error, context);
        }
        // Held to the inputs it read: a rename since doesn't refuse it. Refused stale, the inputs moved, and the write that moved
        // them started its own recompute, so this one stops.
        var published = await context.StepAsync("publish", t => context.SendAsync(
            new PublishEstimate(due.Campaign, due.Tenant, campaign.Version, campaign.Inputs, estimate.Value.Engine, estimate.Value.Policy, estimate.Value.Cost), t), ct);
        if (!published.IsSuccess && published.Error.Code != LeveeErrors.Stale)
        {
            Fail(published.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
// end-snippet

internal sealed class ReadCampaignHandler(ICampaigns campaigns) : IOperationHandler<ReadCampaign, CampaignView>
{
    public async Task<Result<CampaignView>> HandleAsync(ReadCampaign operation, OperationContext context, CancellationToken ct) =>
        await campaigns.FindAsync(new CampaignId(operation.Campaign), ct) is { } campaign
            ? new CampaignView(campaign.Id.Value, campaign.Rate, campaign.Allowance, campaign.Version, await campaigns.InputsOfAsync(campaign, ct))
            : Error.NotFound("campaign.missing", "There's no such campaign.");
}

// begin-snippet: derived-publish-handler
// It never loads the campaign: its commit takes it for share and, if its version moved, compares its inputs with the ones read,
// so the fingerprint it appends is the campaign's inputs' as it commits.
internal sealed class PublishEstimateHandler(IEstimates estimates) : IOperationHandler<PublishEstimate, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishEstimate operation, OperationContext context, CancellationToken ct)
    {
        await estimates.AppendAsync(new CampaignId(operation.Campaign), operation.Tenant,
            new EstimateFingerprint(operation.Inputs, operation.Engine, operation.Policy), operation.Cost, quick: false, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: backfill-start
internal sealed class StartEstimateBackfillHandler(IJobs jobs) : IOperationHandler<StartEstimateBackfill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartEstimateBackfill operation, OperationContext context, CancellationToken ct)
    {
        // One walk per engine and policy: started again while it's queued or running, it's skipped. Each run resumes at its
        // next page, so its timeout is a run's, not the whole walk's; it needs at least one page.
        await jobs.StartAsync(new EstimateBackfillDue(EstimateEngine.Version, EstimateEngine.Policy),
            new JobOptions(MaxAttempts: 10, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: backfill-process
internal sealed record EstimateBackfillDue(int Engine, int Policy);

internal sealed class EstimateBackfill : IProcess<EstimateBackfillDue>
{
    public async Task RunAsync(EstimateBackfillDue due, ProcessContext context, CancellationToken ct)
    {
        // Each page a step: a run that ends between pages resumes at the next, and a page's jobs are queued once.
        var queued = await context.EachPageAsync("stale campaigns", Guid.Empty, after => new QueueStaleEstimates(after, due.Engine, due.Policy), ct);
        if (!queued.IsSuccess)
        {
            if (queued.Error.Kind == ErrorKind.Unavailable)
            {
                context.Snooze(queued.Error.RetryAfter ?? TimeSpan.FromMinutes(5));
            }
            throw new InvalidOperationException($"{queued.Error.Code}: {queued.Error.Message}");
        }
    }
}
// end-snippet

// begin-snippet: backfill-page
internal sealed class QueueStaleEstimatesHandler(IEstimates estimates, IJobs jobs) : IOperationHandler<QueueStaleEstimates, EstimatesQueued>
{
    private const int Page = 500;

    public async Task<Result<EstimatesQueued>> HandleAsync(QueueStaleEstimates operation, OperationContext context, CancellationToken ct)
    {
        // Keyset: past the cursor, by id, so a page reads only its own rows and one transaction holds no more than a page.
        var stale = await estimates.StaleAsync(operation.After, operation.Engine, operation.Policy, Page, ct);
        var queued = 0;
        foreach (var campaign in stale)
        {
            // One job per campaign, the same recompute its own writes start, for its inputs as they are, on the backfill's queue,
            // whose workers set the pace. Unique skips one still queued or running.
            var started = await jobs.StartAsync(new EstimateDue(campaign.Id.Value, campaign.Tenant, Inputs: null, operation.Engine, operation.Policy),
                new JobOptions(Queue: "backfill", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
            queued += started.Duplicate ? 0 : 1;
        }
        return new EstimatesQueued(queued, stale.Count == 0 ? operation.After : stale[^1].Id.Value, Done: stale.Count < Page);
    }
}
// end-snippet
