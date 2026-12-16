// fires: LEVEE205
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee205;

// begin-snippet: levee205-wrong
// Wrong: nothing says what answers it in Development, so a handler grows an if (IsDevelopment()) around it.
[Provider("zip_lookup")]
internal sealed class ZipApi(ProviderClient<ZipApi> zips)
{
    [ProviderAction("zips.find", Acts.Reads)]
    public Task<Result<ZipPlace>> FindAsync(string zip, CancellationToken ct) =>
        zips.SendAsync<ZipPlace>(ProviderRequest.Get($"zips/{Uri.EscapeDataString(zip)}"), ct);
}
// end-snippet

internal sealed record ZipPlace(string City);
