// fires: LEVEE213
// role: Adapter
using System.Net;
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee213;

[Provider("billing", Platform = true)]
internal sealed class BillingApi(ProviderClient<BillingApi> platform)
{
    [ProviderAction("invoices.find", Acts.Reads)]
    public Task<Result<InvoicesView>> InvoicesFindAsync(InvoicesFind input, CancellationToken ct) =>
        platform.SendAsync(ProviderRequest.Post("invoices.find", input), static reply => reply.Answer<InvoicesView>(), ct);
}

internal sealed record InvoicesFind(Guid Id);

internal sealed record InvoicesView(Guid Id, string Customer);

[StandIn(typeof(BillingApi))]
internal sealed class BillingStandIn : IBillingApiStandIn
{
    // begin-snippet: levee213-wrong
    // Written against an earlier interface: nothing calls it, so invoices.find answers nothing and Development refuses it.
    public StandInAnswer InvoicesFind(StandInRequest request) =>
        StandInAnswer.Json(HttpStatusCode.OK, new InvoicesView(request.Body<InvoicesFind>().Id, "ada"));
    // end-snippet
}
