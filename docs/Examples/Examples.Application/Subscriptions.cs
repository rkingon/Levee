using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface ISubscriptions : IRepository<Subscription>
{
    Task<Subscription?> FindAsync(Guid id, CancellationToken ct);
}

[Port(SelectedBy = "Providers:Payments")]
public interface IPayments
{
    Task<Result<Unit>> ChargeAsync(Guid subscription, decimal amount, string sendId, CancellationToken ct);
}

internal sealed class RenewSubscriptionHandler(ISubscriptions subscriptions, IJobs jobs) : IOperationHandler<RenewSubscription, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RenewSubscription operation, OperationContext context, CancellationToken ct)
    {
        if (await subscriptions.FindAsync(operation.Subscription, ct) is not { } subscription)
        {
            return Error.NotFound("subscriptions.unknown", "No such subscription.");
        }
        var period = subscription.Renew();
        // begin-snippet: key-enqueue
        // The operation that decides to charge copies what the charge is into the job's input: its send id names the
        // subscription and the period it's for, so the operation run again makes the same one.
        var queued = await jobs.EnqueueAsync(new ChargeSubscription(subscription.Id, period.Amount, SendId: $"{subscription.Id}:{period.Id}"), null, ct);
        // end-snippet
        return queued.Map(_ => Unit.Value);
    }
}

internal sealed class ChargeSubscriptionHandler(IPayments payments) : IOperationHandler<ChargeSubscription, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChargeSubscription operation, OperationContext context, CancellationToken ct) =>
        payments.ChargeAsync(operation.Subscription, operation.Amount, operation.SendId, ct);
}
