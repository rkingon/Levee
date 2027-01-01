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
    /// The members the projection reads its client's id and secret from, found by handing it a record of stand-in values
    /// alone (a mark per text member, an address per URI member) and seeing which marks come back: the configuration's values
    /// never reach it. Opaque where it fails on them or hands back none.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever the app's projection throws on stand-in values, it's told by its kind alone.")]
    private static (IReadOnlyList<string> Members, string? Opaque) Read(BoundSettings bound, ClientProjection projection)
    {
        var marks = bound.Record.Members.Where(m => m.Type == typeof(string)).ToDictionary(m => m.Name, _ => "levee-probe-" + Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        ClientCredentials client;
        try
        {
            client = projection.Client(bound.Probe(m =>
                m.Type == typeof(string) ? marks[m.Name]
                : m.Type == typeof(Uri) ? new Uri($"https://levee.invalid/{Uri.EscapeDataString(m.Name)}")
                : null));
        }
        catch (Exception e)
        {
            return ([], $"it throws {e.GetType().Name} on a record of stand-in values");
        }
        var read = marks.Where(m => client.ClientId.Contains(m.Value, StringComparison.Ordinal) || client.Secret.Contains(m.Value, StringComparison.Ordinal))
            .Select(m => m.Key).ToList();
        return read.Count == 0 ? ([], "it reads the client's id and secret from none of the record's members") : (read, null);
    }
}
