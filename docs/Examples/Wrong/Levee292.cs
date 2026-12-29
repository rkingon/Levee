// fires: LEVEE292
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee292;

public sealed record AcmeAvmSettings(Uri Url, [property: Secret] string Token);

[Provider("acme_avm", Dev = DevUses.Sandbox)]
internal sealed class AcmeAvmApi(ProviderClient<AcmeAvmApi> acme, AcmeAvmSettings settings)
{
    // begin-snippet: levee292-wrong
    // Wrong: the token in the query, so every kept answer's key is made of it.
    [ProviderAction("valuations.find", Acts.Reads, Keeps = true)]
    public Task<Result<AcmeValuation>> ValuationAsync(string address, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}").WithQuery("token", settings.Token),
            static reply => reply.Read<AcmeValuation>().KeepFor(TimeSpan.FromDays(14)), ct);
    // end-snippet
}

internal sealed record AcmeValuation(string Address, decimal Value);
