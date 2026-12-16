// fires: LEVEE209
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee209;

public sealed record AcmePush(string Device, string Title);

[Provider("acme_push", Dev = DevUses.Drop)]
public sealed class AcmePushApi(ProviderClient<AcmePushApi> acme)
{
    [ProviderAction("devices.read", Acts.Reads)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => acme.SendAsync<Unit>(ProviderRequest.Get("devices"), ct);

    // begin-snippet: levee209-wrong
    // Marked a delivery, and not an action: nothing says what it does at the vendor, so nothing sends it.
    [Delivers(DeliveryChannel.Push)]
    public Task<Result<Unit>> NotifyAsync(AcmePush push, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
    // end-snippet
}
