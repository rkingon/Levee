// fires: LEVEE252
// role: Web
using Levee;

namespace Examples.Wrong.Levee252;

internal static class DriveCallback
{
    // begin-snippet: levee252-wrong
    // A callback the web reads by hand: nothing checked that this browser began the attempt its state names.
    public static OAuthConsentCallback Read(string tenant, string state, string code) => new(tenant, state, code);
    // end-snippet
}
