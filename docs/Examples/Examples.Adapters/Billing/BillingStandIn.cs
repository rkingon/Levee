using Levee;
using Levee.Http;

namespace Examples.Adapters.Billing;

// begin-snippet: platform-standin
// Billing answered in Development as its contract has it, chosen for a run with no code changed:
// dotnet levee dev --scenario billing=demo. An operation not written here answers nothing, and a call to it is refused.
[StandIn(typeof(BillingApi), Scenario = "demo")]
internal sealed class BillingDemo : IBillingApiStandIn
{
    public StandInAnswer<InvoicesInvoiceView>? InvoicesRaise(InvoicesRaise input, StandInRequest request) => input.Customer switch
    {
        "nobody" => Vendor.Refuses(Error.NotFound(BillingErrors.CustomerUnknown, "No such customer.")),
        _ => new InvoicesInvoiceView(input.Id, input.Customer, input.Amount, input.Currency, InvoicesState.Paid, new InvoicesCard("4242")),
    };

    // A list is answered as its contract's interface, which no conversion takes.
    public StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>? InvoicesList(InvoicesList input, StandInRequest request) =>
        StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>.Success([]);

    // A subscription's items, then its end; or .ThenFails(error) to end as the platform would with a failure.
    public StandInItems<SupportMessageView>? SupportWatch(SupportWatch input, StandInRequest request) =>
        StandInItems<SupportMessageView>.Of(new SupportMessageView(Guid.NewGuid(), "support", $"Hello, {input.Customer}.", DateTimeOffset.UnixEpoch));
}
// end-snippet
