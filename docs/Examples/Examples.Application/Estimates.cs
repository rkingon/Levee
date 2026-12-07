using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

// begin-snippet: derived-input-write
internal sealed class RevisePlanHandler(IPlans plans, IEstimates estimates, IJobs jobs, IFlush flush) : IOperationHandler<RevisePlan, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(RevisePlan operation, OperationContext context, CancellationToken ct)
    {
        if (await plans.FindAsync(new PlanId(operation.Plan), ct) is not { } plan)
        {
            return Error.NotFound("plan.missing", "There's no such plan.");
        }
        var quick = EstimateEngine.Quick(operation.Rate, operation.Budget);
        if (plan.Revise(operation.Rate, operation.Budget))
        {
            // Written first, so the inputs' fingerprint is of what this write leaves.
            await flush.FlushAsync(ct);
            var inputs = await plans.InputsOfAsync(plan, ct);
            // The estimate a write can afford, in its own transaction, stamped with what it was computed from: the caller
            // sees an estimate at once, and it's never mistaken for the full one.
            await estimates.AppendAsync(plan.Id, plan.Tenant, EstimateEngine.Fingerprint(inputs), quick, quick: true, ct);
            // The full estimate runs for minutes: a process with a timeout of its own, queued only if this commits.
            await jobs.StartAsync(new EstimateDue(plan.Id.Value, plan.Tenant, inputs, EstimateEngine.Version, EstimateEngine.Policy),
                new JobOptions(Queue: "estimates", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        }
        return new EstimateView(quick, Quick: true, Stale: false);
    }
}
// end-snippet

// begin-snippet: derived-read
internal sealed class CurrentEstimateHandler(IPlans plans, IEstimates estimates) : IOperationHandler<CurrentEstimate, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(CurrentEstimate operation, OperationContext context, CancellationToken ct)
    {
        if (await plans.FindAsync(new PlanId(operation.Plan), ct) is not { } plan)
        {
            return Error.NotFound("plan.missing", "There's no such plan.");
        }
        // The estimate of the plan's inputs as they are; failing that, its newest, of other inputs.
        var inputs = await plans.InputsOfAsync(plan, ct);
        if (await estimates.LatestAsync(plan.Id, inputs, ct) is not { } latest)
        {
            return Error.NotFound("estimate.none", "This plan has no estimate yet.");
        }
        // Not what the plan and the app are now: shown all the same, the last good one, marked stale.
        var stale = latest.Fingerprint != EstimateEngine.Fingerprint(inputs);
        return new EstimateView(latest.Cost, latest.Quick, stale);
    }
}
// end-snippet
