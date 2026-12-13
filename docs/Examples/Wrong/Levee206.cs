// fires: LEVEE206
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee206;

// begin-snippet: levee206-wrong
// Wrong: dropped, the count answers its caller as sent, with no count to read.
[Provider("acme_pixel", Dev = DevUses.Drop)]
internal sealed class AcmePixelApi(ProviderClient<AcmePixelApi> pixel)
{
    [ProviderAction("visits.track", Acts.Idempotently)]
    public Task<Result<Unit>> TrackAsync(AcmeVisit visit, CancellationToken ct) =>
        pixel.SendAsync<Unit>(ProviderRequest.Put($"visits/{Uri.EscapeDataString(visit.Id)}", visit), ct);

    [ProviderAction("visits.count", Acts.Reads)]
    public Task<Result<AcmeVisits>> CountAsync(CancellationToken ct) =>
        pixel.SendAsync<AcmeVisits>(ProviderRequest.Get("visits/count"), ct);
}
// end-snippet

internal sealed record AcmeVisit(string Id, string Page);

internal sealed record AcmeVisits(int Count);
