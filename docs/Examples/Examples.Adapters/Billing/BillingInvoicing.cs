using Examples.Application;
using Levee;
using Levee.Http;

namespace Examples.Adapters.Billing;

// begin-snippet: platform-adapter
// The other platform's types stop here: the app's port answers in the app's own words, and its own codes.
[Adapter]
internal sealed class BillingInvoicing(BillingApi billing) : IInvoicing
{
    public async Task<Result<RaisedInvoice>> RaiseAsync(Guid id, string customer, long cents, [SendId] Guid sendId, CancellationToken ct)
    {
        var raised = await billing.InvoicesRaiseAsync(new InvoicesRaise(id, customer, cents, new KernelCurrency("USD")), sendId.ToString(), ct);
        return raised.MapRefusals(refused => refused.Code switch
        {
            BillingErrors.CustomerUnknown => Error.Validation("invoicing.no_account", "The customer has no billing account."),
            _ => null, // provider.unexpected_response: a code of theirs is none of this app's
        }).Map(invoice => new RaisedInvoice(invoice.Id, invoice.State == InvoicesState.Paid));
    }

    public async Task<Result<IAsyncEnumerable<string>>> SupportAsync(string customer, CancellationToken ct) =>
        (await billing.SupportWatchAsync(new SupportWatch(customer), ct)).MapRefusals().Map(thread => thread.Select(message => message.Text));
}
// end-snippet
