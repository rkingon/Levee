using System.Globalization;
using System.Net;

namespace Levee.Cli;

/// <summary>
/// The issuer each Host that signs in is served as this run, where dev knows it: the public URL <c>--public-url</c> names (a
/// tunnel's, for a phone), or the one its settings pin on this machine, moved to the port dev gave it. What a web's authority
/// is then: the Host's issuer, since discovery sends every client to the endpoints the issuer names.
/// </summary>
internal static class DevIssuers
{
    /// <summary>The setting a Host's sign-in reads its issuer from, as the variable dev sets.</summary>
    internal const string IssuerVariable = "Identity__Issuer";

    internal const string IssuerSetting = "Identity:Issuer";

    /// <param name="Issuers">Each Host's issuer dev knows, by its project: a web's authority.</param>
    /// <param name="Set">Each Host's issuer dev sets, by its project (<see cref="IssuerVariable"/>).</param>
    /// <param name="Public">Each Host's public URL, by its project, handed with its collector (<see cref="DevShapes.PublicUrlVariable"/>).</param>
    /// <param name="Said">What dev says of them as it starts.</param>
    internal sealed record Issued(IReadOnlyDictionary<string, string> Issuers, IReadOnlyDictionary<string, string> Set, IReadOnlyDictionary<string, string> Public,
        IReadOnlyList<string> Said);

    /// <param name="issuer">A Host's own issuer setting and where it's set, as it would read it; its settings as dev reads them unless given.</param>
    internal static Issued Of(IReadOnlyList<DevPorts.Assigned> ports, IReadOnlyList<string> publicUrls, Func<string, string?> environment,
        Func<Dev.Runnable, (string Value, string Where)?>? issuer = null)
    {
        issuer ??= host => DevDatabase.HostSettings.Set(DevDatabase.HostSettings.Of(host, environment), IssuerSetting);
        var signing = ports.Where(p => !p.Runnable.Web && p.Runnable.SignsIn).ToList();
        var served = PublicUrls(publicUrls, signing, environment);
        Dictionary<string, string> issuers = new(StringComparer.Ordinal), set = new(StringComparer.Ordinal), handed = new(StringComparer.Ordinal);
        List<string> said = [];
        foreach (var host in signing)
        {
            var project = host.Runnable.Project;
            if (served.TryGetValue(project, out var url))
            {
                (issuers[project], set[project], handed[project]) = (url.AbsoluteUri, url.AbsoluteUri, url.AbsoluteUri);
                said.Add($"{host.Runnable.Name}: served at {url.AbsoluteUri} too (--public-url), its issuer this run, every web's authority with it. Its dev provider "
                    + "signs in only whom this machine approves, at localhost too: approve the code its page shows, dotnet levee dev signin --challenge <code> --as <your-email>. "
                    + "The tunnel must keep the Host header it was reached at.");
                continue;
            }
            if (issuer(host.Runnable) is not { } configured || !Uri.TryCreate(configured.Value, UriKind.Absolute, out var pinned)
                || pinned.Scheme is not ("http" or "https") || !OnThisMachine(pinned))
            {
                continue;
            }
            DevPorts.Launched[] listens = [new(host.Scheme, host.Port), .. host.Also];
            if (listens.Any(l => l.Scheme == pinned.Scheme && l.Port == pinned.Port))
            {
                issuers[project] = pinned.AbsoluteUri;
            }
            else if (listens.FirstOrDefault(l => l.Scheme == pinned.Scheme) is { } same)
            {
                var moved = new UriBuilder(pinned) { Port = same.Port }.Uri.AbsoluteUri;
                (issuers[project], set[project]) = (moved, moved);
                said.Add($"{host.Runnable.Name}: its {IssuerSetting} ({configured.Where}) is {pinned.AbsoluteUri}, and dev serves its {pinned.Scheme} on port "
                    + $"{same.Port.ToString(CultureInfo.InvariantCulture)}, so its issuer this run is {moved} ({IssuerVariable}).");
            }
            else
            {
                said.Add($"{host.Runnable.Name}: its {IssuerSetting} ({configured.Where}) is {pinned.AbsoluteUri}, and dev serves it no {pinned.Scheme} this run, so its "
                    + $"tokens would name an issuer it isn't reached at. Fix: give it one, dotnet levee dev --port {host.Runnable.Name}={pinned.Scheme}:NNNN.");
            }
        }
        return new(issuers, set, handed, said);
    }

    /// <summary>
    /// The <c>--public-url [NAME=]https://...</c> values, by the project of the Host each names: one dev runs that signs people in
    /// with Levee.Identity, in Development, where its dev provider is; NAME left out where there's one such Host.
    /// </summary>
    internal static IReadOnlyDictionary<string, Uri> PublicUrls(IReadOnlyList<string> values, IReadOnlyList<DevPorts.Assigned> signing, Func<string, string?> environment)
    {
        var urls = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var bare = value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            var parts = bare ? [value] : value.Split('=', 2, StringSplitOptions.TrimEntries);
            var text = parts[^1];
            if (parts.Length == 1 && !bare || !Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0
                || url.Query.Length > 0 || url.Fragment.Length > 0 || url.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4) || OnThisMachine(url))
            {
                throw new CliException($"--public-url {value} isn't a public https URL with no user, query or fragment. "
                    + "Fix: --public-url https://<your-tunnel>/, the address a tunnel serves the Host at (cloudflared tunnel --url https://localhost:<its-port>).");
            }
            var host = parts.Length == 1
                ? signing.Count == 1 ? signing[0]
                    : throw new CliException(signing.Count == 0
                        ? $"--public-url {value}: dev runs no Host that listens and signs people in with Levee.Identity, so none is served there. Fix: drop --public-url."
                        : $"--public-url {value} names no Host, and dev runs {string.Join(", ", signing.Select(s => s.Runnable.Name))} that sign people in. "
                            + $"Fix: name one, --public-url {signing[0].Runnable.Name}={text}.")
                : signing.FirstOrDefault(s => string.Equals(s.Runnable.Name, parts[0], StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(s.Runnable.Project), parts[0], StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"--public-url {value} names {parts[0]}, which isn't a Host dev runs that listens and signs people in with Levee.Identity"
                    + $" ({(signing.Count == 0 ? "it runs none" : string.Join(", ", signing.Select(s => s.Runnable.Name)))}). Fix: name one of them.");
            if (!Dev.EnvironmentOf(host.Runnable, environment).Development)
            {
                throw new CliException($"--public-url {value} names {host.Runnable.Name}, which dev runs outside Development, where no dev provider answers. "
                    + "Fix: run it in Development, or drop --public-url.");
            }
            if (!urls.TryAdd(host.Runnable.Project, url))
            {
                throw new CliException($"--public-url gives {host.Runnable.Name} two public URLs. Fix: one, the tunnel's.");
            }
        }
        return urls;
    }

    /// <summary>A URL only this machine answers: localhost, a name under it, or a loopback address.</summary>
    private static bool OnThisMachine(Uri url) =>
        url.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || url.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(url.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
}
