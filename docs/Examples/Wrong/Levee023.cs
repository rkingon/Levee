// fires: LEVEE023
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee023;

[Provider("acme_pay", Dev = DevUses.Sandbox)]
internal sealed class AcmePayApi(ProviderClient<AcmePayApi> acme)
{
    // begin-snippet: levee023-wrong
    // Wrong: a fresh key on every attempt, so a retry the vendor already took is charged again.
    [ProviderAction("charges.create", Acts.ByKey)]
    public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, CancellationToken ct) =>
        acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(Guid.NewGuid().ToString()), ct);
    // end-snippet
}

internal sealed record AcmeChargeRequest(string Customer, decimal Amount);

internal sealed record AcmeCharge(string Id);
