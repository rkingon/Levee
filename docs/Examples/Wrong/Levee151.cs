// fires: LEVEE151
// role: Adapter
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee151;

public sealed record DriveCode(string GrantType, string Code, string RedirectUri);

public sealed record DriveToken(string AccessToken, string RefreshToken);

[Provider("acme_drive_auth", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
public sealed class AcmeDriveAuthApi(ProviderClient<AcmeDriveAuthApi> auth)
{
    // begin-snippet: levee151-wrong
    // The member's code, exchanged by hand: a callback delivered twice exchanges it twice, and the tokens are the app's to keep.
    [ProviderAction("token.code", Acts.Reads)]
    public Task<Result<DriveToken>> ExchangeAsync(string code, CancellationToken ct) =>
        auth.SendAsync<DriveToken>(ProviderRequest.PostForm("oauth/token", new DriveCode("authorization_code", code, "https://app.example/drive/callback")), ct);
    // end-snippet
}
