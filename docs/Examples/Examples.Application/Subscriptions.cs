using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface ISubscriptions : IRepository<Subscription>
{
    Task<Subscription?> FindAsync(Guid id, CancellationToken ct);
}

// begin-snippet: send-id-port
// What names one charge, made by the operation that decides it: every method it's carried by marks it.
[Port(SelectedBy = "Providers:Payments")]
public interface IPayments
{
    Task<Result<Unit>> ChargeAsync(Guid subscription, decimal amount, [SendId] string sendId, CancellationToken ct);
}
// end-snippet

internal sealed class RenewSubscriptionHandler(ISubscriptions subscriptions, IJobs jobs) : IOperationHandler<RenewSubscription, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RenewSubscription operation, OperationContext context, CancellationToken ct)
    {
        if (await subscriptions.FindAsync(operation.Subscription, ct) is not { } subscription)
        {
            return Error.NotFound("subscriptions.unknown", "No such subscription.");
        }
        // begin-snippet: key-enqueue
        // The period is the command's, and one already paid is renewed again as nothing: the same intent arriving twice (a
        // second job, an operator's rerun) charges once. The send id names the subscription and that period, so the
        // charge is one act at the vendor however often its job is sent.
        if (subscription.Paid(operation.Period))
        {
            return Unit.Value;
        }
        if (operation.Period != subscription.NextPeriod)
        {
            return Error.Validation("subscriptions.period_ahead", $"The next period to pay is {subscription.NextPeriod}.");
        }
        var period = subscription.Renew();
        var queued = await jobs.EnqueueAsync(new ChargeSubscription(subscription.Id, period.Amount, SendId: $"{subscription.Id}:{period.Id}"), null, ct);
        // end-snippet
        return queued.Map(_ => Unit.Value);
    }
}

// begin-snippet: send-id-handler
// The job's handler passes the send id its input carries, made where the renewal was decided.
internal sealed class ChargeSubscriptionHandler(IPayments payments) : IOperationHandler<ChargeSubscription, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChargeSubscription operation, OperationContext context, CancellationToken ct) =>
        payments.ChargeAsync(operation.Subscription, operation.Amount, operation.SendId, ct);
}
// end-snippet
