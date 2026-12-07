using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

// begin-snippet: derived-input-write
internal sealed class ReviseCampaignHandler(ICampaigns campaigns, IEstimates estimates, IJobs jobs, IFlush flush) : IOperationHandler<ReviseCampaign, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(ReviseCampaign operation, OperationContext context, CancellationToken ct)
    {
        if (await campaigns.FindAsync(new CampaignId(operation.Campaign), ct) is not { } campaign)
        {
            return Error.NotFound("campaign.missing", "There's no such campaign.");
        }
        var quick = EstimateEngine.Quick(operation.Rate, operation.Allowance);
        if (campaign.Revise(operation.Rate, operation.Allowance))
        {
            // Written first, so the inputs' fingerprint is of what this write leaves.
            await flush.FlushAsync(ct);
            var inputs = await campaigns.InputsOfAsync(campaign, ct);
            // The estimate a write can afford, in its own transaction, stamped with what it was computed from: the caller
            // sees an estimate at once, and it's never mistaken for the full one.
            await estimates.AppendAsync(campaign.Id, campaign.Tenant, EstimateEngine.Fingerprint(inputs), quick, quick: true, ct);
            // The full estimate runs for minutes: a process with a timeout of its own, queued only if this commits.
            await jobs.StartAsync(new EstimateDue(campaign.Id.Value, campaign.Tenant, inputs, EstimateEngine.Version, EstimateEngine.Policy),
                new JobOptions(Queue: "estimates", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        }
        return new EstimateView(quick, Quick: true, Stale: false);
    }
}
// end-snippet

// begin-snippet: derived-read
internal sealed class CurrentEstimateHandler(ICampaigns campaigns, IEstimates estimates) : IOperationHandler<CurrentEstimate, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(CurrentEstimate operation, OperationContext context, CancellationToken ct)
    {
        if (await campaigns.FindAsync(new CampaignId(operation.Campaign), ct) is not { } campaign)
        {
            return Error.NotFound("campaign.missing", "There's no such campaign.");
        }
        // The estimate of the campaign's inputs as they are; failing that, its newest, of other inputs.
        var inputs = await campaigns.InputsOfAsync(campaign, ct);
        if (await estimates.LatestAsync(campaign.Id, inputs, ct) is not { } latest)
        {
            return Error.NotFound("estimate.none", "This campaign has no estimate yet.");
        }
        // Not what the campaign and the app are now: shown all the same, the last good one, marked stale.
        var stale = latest.Fingerprint != EstimateEngine.Fingerprint(inputs);
        return new EstimateView(latest.Cost, latest.Quick, stale);
    }
}
// end-snippet
