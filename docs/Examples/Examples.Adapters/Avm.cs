using System.Net;
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

[Provider("avm", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AvmApi(ProviderClient<AvmApi> avm)
{
    // begin-snippet: kept-action
    // A valuation is paid for and good for two weeks; "none" for a day. The reply decides, since a vendor may say "not found"
    // inside a 200. Asked again within it, by any call of the scope's, it sends nothing.
    [ProviderAction("valuations.find", Acts.Reads, Billed = true, Keeps = true)]
    public Task<Result<AvmValuation?>> ValuationAsync(string address, bool fresh, CancellationToken ct) =>
        avm.SendAsync(Valuation(address, fresh), static reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AvmValuation>().Map<AvmValuation?>(v => v).KeepFor(TimeSpan.FromDays(14)),
            HttpStatusCode.NotFound => reply.KeepFor<AvmValuation?>(null, TimeSpan.FromDays(1)),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet

    // begin-snippet: kept-forget
    // From a write's handler: every valuation kept under the provider's own key for this scope, or the one for an address
    // (erasure, an answer found wrong).
    public Task<Result<Unit>> ForgetAsync(CancellationToken ct) => avm.ForgetAsync(ct);

    public Task<Result<Unit>> ForgetAsync(string address, CancellationToken ct) => avm.ForgetAsync(nameof(ValuationAsync), Valuation(address, fresh: false), ct);
    // end-snippet

    // begin-snippet: kept-fresh
    // The same request every time, the vendor's key the registration's (never part of it): Fresh() skips the lookup for this
    // call, and what it keeps replaces what was kept.
    private static ProviderRequest Valuation(string address, bool fresh)
    {
        var request = ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}");
        return fresh ? request.Fresh() : request;
    }
    // end-snippet
}

internal sealed record AvmValuation(string Address, decimal Value);

internal static class AvmSetup
{
    [AdapterSetup]
    internal static void AddAvm(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AvmApi>(http => http.BaseAddress = new Uri(configuration["Avm:Url"] ?? "https://api.avm.example/"));
}
