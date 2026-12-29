// fires: LEVEE291
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee291;

[Provider("acme_avm", Dev = DevUses.Sandbox)]
internal sealed class AcmeAvmApi(ProviderClient<AcmeAvmApi> acme)
{
    // begin-snippet: levee291-wrong
    // Wrong: the read writes the caller's own label into the answer it keeps, which the next caller is then answered.
    [ProviderAction("valuations.find", Acts.Reads, Keeps = true)]
    public Task<Result<AcmeValuation>> ValuationAsync(string address, string label, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}"),
            reply => reply.Read<AcmeValuation>().Map(v => v with { Label = label }).KeepFor(TimeSpan.FromDays(14)), ct);
    // end-snippet
}

internal sealed record AcmeValuation(string Address, decimal Value, string? Label);
