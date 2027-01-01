using Microsoft.Extensions.DependencyInjection;

namespace Levee.Http;

/// <summary>A client-credentials client made by the app's projection of its settings record (<c>AddLeveeClientCredentials&lt;TSettings&gt;</c>).</summary>
internal sealed record ClientProjection(string Provider, Type Settings, Func<object, ClientCredentials> Client);

/// <summary>
/// A credential configured outside Development for a provider Levee answers itself there, from a source Levee registered:
/// its key record (<c>AddLeveeKey</c>, a keyed client), or the members a projected client reads. Named by key, never by
/// value; the registration itself is never refused.
/// </summary>
internal static class StoodInCredentials
{
    public static IEnumerable<string> Problems(IServiceProvider services, ProviderRegistration provider, string uses)
    {
        var settings = services.GetServices<BoundSettings>().ToList();
        foreach (var registration in services.GetServices<KeyRegistration>().Where(r => r.Provider.Name == provider.Name))
        {
            var configured = settings.FirstOrDefault(b => b.Record.Type == registration.Record)?.ConfiguredKeys() ?? [];
            if (configured.Count > 0)
            {
                var what = registration.Key is null ? "its client's key" : "its key";
                yield return ProviderDevChecks.CredentialStoodIn.Format(provider.Name, uses, $"{what} is", registration.Record.Name, string.Join(", ", configured));
            }
        }
        foreach (var projection in services.GetServices<ClientProjection>().Where(p => p.Provider == provider.Name))
        {
            var bound = settings.FirstOrDefault(b => b.Record.Type == projection.Settings);
            var (members, opaque) = bound is null ? ([], "it isn't a [Settings] record") : Read(bound, projection);
            if (opaque is not null)
            {
                yield return ProviderDevChecks.OpaqueClientStoodIn.Format(provider.Name, uses, projection.Settings.Name, opaque);
                continue;
            }
            var configured = bound!.ConfiguredKeys(members);
            if (configured.Count > 0)
            {
                yield return ProviderDevChecks.CredentialStoodIn.Format(provider.Name, uses, "its client is", projection.Settings.Name, string.Join(", ", configured));
            }
        }
    }

    /// <summary>
    /// The members the projection reads its client's id and secret from, found by handing it records of stand-in values alone
    /// (a mark per text member, an address per URI member), so the configuration's values never reach it. Each of the id and
    /// the secret must come back as one member's mark, unchanged; then, for each, the member found is left unset and it's
    /// asked again, so one read only where another is unset (a fallback) is found too, until the answer holds no mark.
    /// Opaque, and so refused, where the first answer isn't two marks or any answer holds a mark changed.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever the app's projection throws on stand-in values, it's told by its kind alone.")]
    private static (IReadOnlyList<string> Members, string? Opaque) Read(BoundSettings bound, ClientProjection projection)
    {
        var marks = bound.Record.Members.Where(m => m.Type == typeof(string)).ToDictionary(m => m.Name, _ => "levee-probe-" + Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        ClientCredentials? Asked(IReadOnlyCollection<string> unset)
        {
            try
            {
                return projection.Client(bound.Probe(m =>
                    m.Type == typeof(string) ? (unset.Contains(m.Name) ? null : marks[m.Name])
                    : m.Type == typeof(Uri) ? new Uri($"https://levee.invalid/{Uri.EscapeDataString(m.Name)}")
                    : null));
            }
            catch (Exception)
            {
                return null;
            }
        }
        string? Member(string value) => marks.FirstOrDefault(m => m.Value == value).Key;
        bool Changed(string value) => Member(value) is null && marks.Values.Any(mark => value.Contains(mark, StringComparison.Ordinal));
        if (Asked([]) is not { } first)
        {
            return ([], "it throws on a record of stand-in values");
        }
        if (Member(first.ClientId) is null || Member(first.Secret) is null)
        {
            return ([], Changed(first.ClientId) || Changed(first.Secret) ? "it reads the client's id or its secret from one of the record's members, changed"
                : "it doesn't read the client's id and its secret each as one of the record's members, unchanged");
        }
        var read = new List<string>();
        foreach (var of in new Func<ClientCredentials, string>[] { c => c.ClientId, c => c.Secret })
        {
            var unset = new List<string>();
            for (var answer = first; answer is not null && Member(of(answer)) is { } member && !unset.Contains(member); answer = Asked(unset))
            {
                read.Add(member);
                unset.Add(member);
            }
            if (Asked(unset) is { } last && Changed(of(last)))
            {
                return ([], "it reads the client's id or its secret from one of the record's members, changed");
            }
        }
        return ([.. read.Distinct()], null);
    }
}
