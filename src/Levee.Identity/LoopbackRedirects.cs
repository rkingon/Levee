using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;

namespace Levee.Identity;

/// <summary>
/// A third-party client's redirect on this device, held as RFC 8252 §7.3 has it: a local client (a CLI, a desktop app) listens
/// on whatever port is free each run, so a loopback redirect matches whatever its port. Everything else is held exactly, and
/// so is every redirect of the Tool's own clients.
/// </summary>
internal sealed class LoopbackRedirects<TApplication>(IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger, IOptionsMonitor<OpenIddictCoreOptions> options, IOpenIddictApplicationStore<TApplication> store)
    : OpenIddictApplicationManager<TApplication>(cache, logger, options, store) where TApplication : class
{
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
