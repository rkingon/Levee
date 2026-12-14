// fires: LEVEE150
// role: Adapter
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee150;

public sealed record DriveRefresh(string GrantType, string RefreshToken);

public sealed record DriveToken(string AccessToken, string RefreshToken);

[Provider("acme_drive_auth", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
public sealed class AcmeDriveAuthApi(ProviderClient<AcmeDriveAuthApi> auth)
{
    // begin-snippet: levee150-wrong
    // The member's refresh token, exchanged by hand: a retry, a job's next run or another node sends it again, and the vendor
    // may revoke the grant for the reuse.
    [ProviderAction("token.refresh", Acts.Reads)]
    public Task<Result<DriveToken>> RefreshAsync(string refreshToken, CancellationToken ct) =>
        auth.SendAsync<DriveToken>(ProviderRequest.PostForm("oauth/token", new DriveRefresh("refresh_token", refreshToken)), ct);
    // end-snippet
}
