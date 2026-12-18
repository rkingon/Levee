using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>What of sign-in is the app's to choose; the rest is composed the same way in every app (<c>builder.AddLeveeHost(host =&gt; host.Identity(o =&gt; ...))</c>).</summary>
public sealed class LeveeIdentityOptions
{
    /// <summary>How long an access token is honored: a web refreshes it before then with its refresh token.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a refresh token lasts unused: how long a session outlives its last request.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(14);

    /// <summary>
    /// The issuer tokens name, the provider's address under its mount (<c>https://example.com/auth/</c>). Left unset, it's the
    /// <c>Identity:Issuer</c> setting; with neither, the Host's own address, as each request reaches it.
    /// </summary>
    public Uri? Issuer { get; set; }

    /// <summary>The setting read for <see cref="Issuer"/> where the app sets none.</summary>
    internal const string IssuerSetting = "Identity:Issuer";

    /// <summary>Where each of the provider's endpoints and pages is.</summary>
    public LeveeIdentityPaths Paths { get; } = new();

    /// <summary>
    /// The sign-in pages the app renders itself, each its own component (<c>o.Pages.Login&lt;SignIn&gt;()</c>); a page it
    /// doesn't name is Levee's plain one.
    /// </summary>
    public LeveeIdentityPageComponents Pages { get; } = new();

    /// <summary>Identity's own options: password rules, lockout's thresholds, what an account must confirm before signing in.</summary>
    public Action<IdentityOptions>? Identity { get; set; }

    /// <summary>How people sign in: each method the app supports, declared; what isn't declared has no page and stores nothing.</summary>
    public SignInMethods SignIn { get; } = new();

    /// <summary>How the Host reads its process's environment, where <c>dotnet levee dev</c> hands it the collector: a test's own, in a test.</summary>
    internal Func<string, string?> Variables { get; set; } = Environment.GetEnvironmentVariable;

    /// <summary>Third-party clients a member consents to, when the app takes them; null when it doesn't.</summary>
    internal LeveeThirdPartyClients? ThirdParty { get; private set; }

    /// <summary>
    /// Takes third-party clients (an MCP connector) that a member consents to, for the resources the Host marks
    /// (<c>.LeveeResource(...)</c>): their consent page, their metadata routes, client metadata documents and, where
    /// <paramref name="configure"/> allows it, dynamic registration. Needs <see cref="Issuer"/>: every URL a client is told is
    /// the issuer's, never a request's own host. With <paramref name="localhost"/>, a client's metadata document is fetched
    /// from this machine too (a connector developed beside the Host): Development's alone, with an issuer on loopback, refused
    /// at start anywhere else.
    /// </summary>
    public LeveeIdentityOptions ThirdPartyClients(Action<LeveeThirdPartyClients>? configure = null, bool localhost = false)
    {
        ThirdParty = new() { Localhost = localhost };
        configure?.Invoke(ThirdParty);
        return this;
    }
}
