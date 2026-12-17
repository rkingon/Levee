using Microsoft.Extensions.DependencyInjection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A third-party client as OpenIddict's own checks read it. Its redirect on this device is held as RFC 8252 §7.3 has it: a
/// local client (a CLI, a desktop app) listens on whatever port is free each run, so a loopback redirect matches whatever its
/// port; everything else is held exactly, and so is every redirect of the Tool's own clients. And it may ask OpenID Connect's
/// <c>profile</c>, which a connector asks beside <c>openid</c> and which grants nothing, and any word a resource offers now:
/// held here, not in its row, so a client kept before it was taken, or before a resource offered the word, has it too. What a
/// word grants is still the consent's.
/// </summary>
internal sealed class ThirdPartyApplications<TApplication>(IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger, IOptionsMonitor<OpenIddictCoreOptions> options, IOpenIddictApplicationStore<TApplication> store,
    IServiceProvider services)
    : OpenIddictApplicationManager<TApplication>(cache, logger, options, store) where TApplication : class
{
    public override async ValueTask<bool> HasPermissionAsync(TApplication application, string permission, CancellationToken cancellationToken = default) =>
        await base.HasPermissionAsync(application, permission, cancellationToken)
        || permission.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal) && Offered(permission[Permissions.Prefixes.Scope.Length..])
            && ThirdParty.Kind(await GetPropertiesAsync(application, cancellationToken)) is not null;

    private bool Offered(string scope) =>
        scope == Scopes.Profile || services.GetService<ThirdPartyResources>()?.Words.Contains(scope, StringComparer.Ordinal) == true;

    public override async ValueTask<bool> ValidateRedirectUriAsync(TApplication application, string uri, CancellationToken cancellationToken = default)
    {
        if (await base.ValidateRedirectUriAsync(application, uri, cancellationToken))
        {
            return true;
        }
        if (LoopbackRedirect.Pattern().Match(uri) is not { Success: true } requested || ThirdParty.Kind(await GetPropertiesAsync(application, cancellationToken)) is null)
        {
            return false;
        }
        foreach (var candidate in await Store.GetRedirectUrisAsync(application, cancellationToken))
        {
            if (LoopbackRedirect.Pattern().Match(candidate) is { Success: true } registered
                && registered.Groups["host"].Value == requested.Groups["host"].Value && registered.Groups["rest"].Value == requested.Groups["rest"].Value)
            {
                return true;
            }
        }
        return false;
    }
}

internal static partial class LoopbackRedirect
{
    // Read from the text as it was sent, never a parsed Uri's normalized form: the port is the only part that may differ.
    [GeneratedRegex(@"^http://(?<host>127\.0\.0\.1|\[::1\]|localhost)(?::\d{1,5})?(?<rest>[/?][^#]*)?$", RegexOptions.CultureInvariant)]
    public static partial Regex Pattern();
}
