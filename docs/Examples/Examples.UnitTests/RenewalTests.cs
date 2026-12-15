using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.UnitTests;

/// <summary>The send id the guide shows names one charge: a renewal run again for the period it paid queues no second one.</summary>
public sealed class RenewalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Renewing_one_period_twice_queues_one_charge_under_one_key()
    {
        var subscription = Subscription.Start(Guid.NewGuid(), "acme", 30m, new DateOnly(2026, 11, 1));
        var jobs = new QueuedJobs();
        var renew = new RenewSubscriptionHandler(new OneSubscription(subscription), jobs);

        var first = await renew.HandleAsync(new RenewSubscription(subscription.Id, "acme", "2026-11"), null!, Ct);
        var again = await renew.HandleAsync(new RenewSubscription(subscription.Id, "acme", "2026-11"), null!, Ct);
        var next = await renew.HandleAsync(new RenewSubscription(subscription.Id, "acme", "2026-12"), null!, Ct);

        Assert.True(first.IsSuccess && again.IsSuccess && next.IsSuccess);
        Assert.Equal([$"{subscription.Id}:2026-11", $"{subscription.Id}:2026-12"], jobs.Charges.Select(c => c.SendId));
    }

    [Fact]
    public async Task A_period_past_the_next_is_refused()
    {
        var subscription = Subscription.Start(Guid.NewGuid(), "acme", 30m, new DateOnly(2026, 11, 1));
        var jobs = new QueuedJobs();

        var skipped = await new RenewSubscriptionHandler(new OneSubscription(subscription), jobs)
            .HandleAsync(new RenewSubscription(subscription.Id, "acme", "2027-01"), null!, Ct);

        Assert.Equal("subscriptions.period_ahead", skipped.Error?.Code);
        Assert.Empty(jobs.Charges);
    }

    private sealed class OneSubscription(Subscription subscription) : ISubscriptions
    {
        public Task<Subscription?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(id == subscription.Id ? subscription : null);
    }

    private sealed class QueuedJobs : IJobs
    {
        public List<ChargeSubscription> Charges { get; } = [];

        public Task<Result<Enqueued>> EnqueueAsync(IOperation operation, JobOptions? options, CancellationToken ct)
        {
            Charges.Add((ChargeSubscription)operation);
            return Task.FromResult<Result<Enqueued>>(new Enqueued(Charges.Count, Duplicate: false));
        }

        public Task<Enqueued> StartAsync<TInput>(TInput input, JobOptions? options, CancellationToken ct)
            where TInput : notnull => throw new NotSupportedException();

        public Task<JobCancelled> CancelAsync(long jobId, CancellationToken ct) => throw new NotSupportedException();
    }
}
