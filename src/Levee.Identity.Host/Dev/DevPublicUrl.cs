using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The public https URL <c>dotnet levee dev --public-url</c> names for this Host (a tunnel's, so a phone reaches it): its
/// issuer, and the one origin beside this machine's its dev provider answers at. While it's served, the provider answers every
/// sign-in by approval alone (<c>dotnet levee dev signin --challenge</c>), at this machine's names too, so a tunnel that
/// rewrites the Host header reaches no form.
/// </summary>
/// <param name="Url">Null where what dev handed isn't one, which refuses the start.</param>
/// <param name="Given">What dev handed, as it was handed.</param>
internal sealed record DevPublicUrl(Uri? Url, string Given)
{
    public static DevPublicUrl? Of(string? given) => string.IsNullOrEmpty(given) ? null
        : new(Uri.TryCreate(given, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0 && url.Query.Length == 0
            && url.Fragment.Length == 0 && url.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 ? url : null, given);

    /// <summary>Whether <paramref name="host"/> is the public URL's own: its name and its port, 443 where the request names none.</summary>
    public bool Answers(HostString host) =>
        Url is { } url && string.Equals(host.Host, url.Host, StringComparison.OrdinalIgnoreCase) && (host.Port ?? 443) == url.Port;

    /// <summary>Whether <paramref name="issuer"/> is the public URL exactly as written: discovery publishes it so, and a client compares it byte for byte.</summary>
    public bool Issues(Uri? issuer) =>
        Url is { } url && issuer is { IsAbsoluteUri: true } && string.Equals(issuer.AbsoluteUri, url.AbsoluteUri, StringComparison.Ordinal);
}

/// <summary>
/// The public URL as the Host starts: one dev could hand, and the Host's issuer. Checked whether or not the Host declares
/// external logins, since the issuer is every client's to trust.
/// </summary>
internal sealed partial class DevPublicAtStart : ILeveeStartCheck
{
    public static readonly DevPublicAtStart Instance = new();

    public static readonly StartupCheck Unfit = new("Security",
        "dotnet levee dev handed the Host the public URL {0} (" + DevShapes.PublicUrlVariable + "), which isn't an https URL with no user, query or fragment. "
        + "Fix: dotnet levee dev --public-url https://<your-tunnel>/, the https address the tunnel serves the Host at.");

    public static readonly StartupCheck IssuerElsewhere = new("Security",
        "dotnet levee dev serves the Host at {0} (--public-url), and its issuer is {1}: the tokens a phone is handed there would name another issuer than the one "
        + "it reached. Fix: leave the issuer to dev while --public-url runs: drop o.Issuer where the Host composes sign-in for Development, or Identity__Issuer "
        + "from its launch profile.");

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var served = services.GetRequiredService<DevPublicUrl>();
        if (served.Url is null)
        {
            return Task.FromResult<IReadOnlyList<string>>([DevPublicAtStart.Unfit.Format(served.Given)]);
        }
        var options = services.GetRequiredService<LeveeIdentityOptions>();
        List<string> problems = [];
        if (!served.Issues(options.Issuer))
        {
            problems.Add(DevPublicAtStart.IssuerElsewhere.Format(served.Url.AbsoluteUri, options.Issuer?.AbsoluteUri ?? "unset, each request's own host"));
        }
        if (options.ThirdParty is { Localhost: true })
        {
            LogNotFetched(services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Identity"), served.Url.AbsoluteUri);
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    [LoggerMessage(LogLevel.Information, "dotnet levee dev serves the Host at {Url} (--public-url), so third-party clients' documents aren't fetched from this machine "
        + "(ThirdPartyClients(localhost: true)) while it does: anyone reaching the tunnel could start that fetch.")]
    private static partial void LogNotFetched(ILogger logger, string url);
}
