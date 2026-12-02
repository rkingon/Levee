namespace Levee.Testing;

/// <summary>
/// A Development token, as a web's Development sign-in makes one, for a test that calls the Host over HTTP or MCP as a
/// signed-in caller: <c>Authorization: Bearer</c> it, and the Host's <c>AddLeveeDevelopment()</c> makes each value a claim of
/// its name, the first who signed in, so its principal is made by the same delegate production's token goes through.
/// Outside a test, <c>dotnet levee token sub=ada tenant=acme</c> prints one.
/// </summary>
[Brief("Signing in while developing with no web: curl, an MCP client, a test over HTTP",
    Shape = "A Development token as the bearer: dotnet levee token sub=ada tenant=acme prints one, and a test makes one with LeveeDevelopmentToken.For((\"sub\", \"ada\"), (\"tenant\", \"acme\")), each value a claim of its name the Host's AddLeveeDevelopment() reads, so its principal is made by the delegate production's token goes through. Development only; never a token format decoded and written by hand.",
    Index = "`dotnet levee token sub=... tenant=...`, or `LeveeDevelopmentToken.For(...)` in a test",
    Doc = "docs/web.md#Signing in")]
public static class LeveeDevelopmentToken
{
    /// <summary>
    /// A token carrying <paramref name="claims"/>, each named as the app's identity provider names it (<c>("sub", "ada")</c>,
    /// <c>("tenant", "acme")</c>), in order: at least one, each named once, none blank.
    /// </summary>
    public static string For(params (string Claim, string Value)[] claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        return DevelopmentToken.Make(claims.Select(c => new KeyValuePair<string, string>(c.Claim, c.Value)));
    }
}
