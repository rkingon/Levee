// fires: LEVEE251
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee251;

public sealed class AcmeDriveApi;

internal static class DriveConsents
{
    // begin-snippet: levee251-wrong
    // The verifier the app made and carried through the browser's state, handed to Levee's exchange.
    public static Task<Result<Unit>> ConsentAsync(AuthorizationCode<AcmeDriveApi> consents, OAuthGrant grant, string code, string verifier, CancellationToken ct) =>
        consents.ConsentAsync(grant, code, ct, verifier);
    // end-snippet
}
