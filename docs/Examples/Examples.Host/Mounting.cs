using System.Net;
using Levee;
using Levee.Identity;
using Microsoft.AspNetCore.HttpOverrides;

namespace Examples.Host;

/// <summary>The Host behind a proxy that mounts it under a path of the site's, its routes at the app's own paths.</summary>
public static class Mounting
{
    // begin-snippet: behind-a-proxy
    // First in the pipeline: the proxy alone names the visitor, the scheme, the host and the mount (the prefix it took off the
    // path), and every redirect, cookie, form and URL Levee writes is beneath that mount from then on.
    public static WebApplication BehindTheProxy(this WebApplication app, IPAddress proxy, string host)
    {
        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
                | ForwardedHeaders.XForwardedPrefix,
        };
        forwarded.KnownProxies.Add(proxy);
        forwarded.AllowedHosts.Add(host);
        app.UseForwardedHeaders(forwarded);
        return app;
    }
    // end-snippet

    // begin-snippet: host-paths
    // Where the Host answers its operations and its probes, where the app composes its operations.
    public static void HostPaths(LeveeOptions o)
    {
        o.Paths.Operations = "/api";   // /ops unless moved; a client's LeveeClientOptions.Prefix names the same
        o.Paths.Live = "/healthz";     // /health/live unless moved
        o.Paths.Ready = "/readyz";     // /health/ready unless moved
    }
    // end-snippet

    // begin-snippet: identity-paths
    // The provider's address under its mount, and any of its paths moved from OpenIddict's and Identity's own.
    public static void IdentityPaths(LeveeIdentityOptions o)
    {
        o.Issuer = new Uri("https://example.com/auth"); // tokens name it, and every URL discovery tells is beneath it
        o.Paths.Token = "/oauth/token";                 // /connect/token unless moved, and each other endpoint the same
        o.Paths.Account = "/account";                   // every sign-in page beneath it, /Identity/Account unless moved
        o.Paths.Pages.Login = "/sign-in";               // a page moved on its own
    }
    // end-snippet
}
