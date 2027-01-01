using Examples.Application;
using Levee;

namespace Examples.Adapters.Billing;

// begin-snippet: platform-adapter
// The other platform's types stop here: the app's port answers in the app's own words, and its own codes.
[Adapter]
internal sealed class BillingInvoicing(BillingApi billing) : IInvoicing
{
    public async Task<Result<RaisedInvoice>> RaiseAsync(Guid id, string customer, long cents, [SendId] string sendId, CancellationToken ct)
    {
        var raised = await billing.InvoicesRaiseAsync(new InvoicesRaise(id, customer, cents, new KernelCurrency("USD")), sendId, ct);
        return raised switch
        {
            { IsSuccess: true } => new RaisedInvoice(raised.Value.Id, raised.Value.State == InvoicesState.Paid),
            { Error.Code: BillingErrors.CustomerUnknown } => Error.Validation("invoicing.no_account", "The customer has no billing account."),
            _ => raised.Error!,
        };
    }

    public async Task<Result<IAsyncEnumerable<string>>> SupportAsync(string customer, CancellationToken ct) =>
        (await billing.SupportWatchAsync(new SupportWatch(customer), ct)).Map(thread => thread.Select(message => message.Text));
}
// end-snippet
