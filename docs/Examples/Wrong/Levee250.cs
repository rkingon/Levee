// fires: LEVEE250
// role: Web
using Microsoft.AspNetCore.Http;

namespace Examples.Wrong.Levee250;

internal static class DriveConnect
{
    // begin-snippet: levee250-wrong
    // The authorization request written by the web: its state and PKCE challenge are this code's to make, keep and check.
    public static IResult Connect(string state, string challenge) =>
        Results.Redirect($"https://auth.acme.example/oauth/authorize?response_type=code&client_id=app&state={state}&code_challenge={challenge}");
    // end-snippet
}
