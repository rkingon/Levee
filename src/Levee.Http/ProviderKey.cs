using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Http;

/// <summary>
/// Where a provider's own key goes on each send that reaches its vendor, read from the provider's key record
/// (<c>[Settings("Section", KeyOf = typeof(TheProvider))]</c>) by the members it names: Levee reads them itself, from the
/// values the record was bound with, as the send is handed to the wire, so no code of the app's runs with the key and a send
/// Development answers itself never has it. Handed to <c>AddLeveeKey</c>.
/// </summary>
public sealed class ProviderKey
{
    private ProviderKey(Type record, CredentialPlace place, SealedPart[] parts)
    {
        foreach (var part in parts.Where(_ => place == CredentialPlace.Header))
        {
            // The last handler before the wire takes these off every request, and a Host names another site on the vendor's address.
            if (TransportEdge.Propagated(part.Name) || string.Equals(part.Name, "Host", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(ProviderKeyChecks.HeaderUnsendable.Format(record.Name, part.Name), nameof(parts));
            }
        }
        if (parts.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { Key: var twice })
        {
            throw new ArgumentException(ProviderKeyChecks.HeaderTwice.Format(record.Name, twice), nameof(parts));
        }
        Record = record;
        Place = place;
        Parts = parts;
    }

    /// <summary>The provider's key record its members are read from.</summary>
    internal Type Record { get; }

    internal CredentialPlace Place { get; }

    /// <summary>Each place it goes and the member of the record read there; with a password, HTTP Basic.</summary>
    internal IReadOnlyList<SealedPart> Parts { get; }

    /// <summary>A bearer token, sent as <c>Authorization: Bearer</c>, its member a <c>[Secret]</c> of the record.</summary>
    public static ProviderKey Bearer<TKey>(Expression<Func<TKey, string?>> token)
        where TKey : class => new(typeof(TKey), CredentialPlace.Header, [new("Authorization", Member(token, secret: true), "Bearer ")]);

    /// <summary>A key in a header of the vendor's (<c>X-Api-Key</c>, say), its member a <c>[Secret]</c> of the record.</summary>
    public static ProviderKey Header<TKey>(string name, Expression<Func<TKey, string?>> value)
        where TKey : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(typeof(TKey), CredentialPlace.Header, [new(name, Member(value, secret: true))]);
    }

    /// <summary>
    /// A key the vendor reads from several headers together (an account's id and its key): one of its members at least a
    /// <c>[Secret]</c> of the record.
    /// </summary>
    public static ProviderKey Headers<TKey>(params (string Name, Expression<Func<TKey, string?>> Value)[] parts)
        where TKey : class
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0)
        {
            throw new ArgumentException("A key is sent in one header or more: name each, (\"<Your-Header>\", key => key.<YourMember>).", nameof(parts));
        }
        foreach (var (name, _) in parts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        }
        var members = parts.Select(p => new SealedPart(p.Name, Member(p.Value, secret: false))).ToArray();
        if (!members.Any(m => Secret(typeof(TKey), m.Member)))
        {
            throw new ArgumentException(ProviderKeyChecks.Unsecret.Format(typeof(TKey).Name, string.Join(", ", members.Select(m => m.Member))), nameof(parts));
        }
        return new(typeof(TKey), CredentialPlace.Header, members);
    }

    /// <summary>
    /// HTTP Basic (RFC 7617), its username and password two members of the record, the password a <c>[Secret]</c> (and may be
    /// empty, as a vendor that takes its key as the username has it).
    /// </summary>
    public static ProviderKey Basic<TKey>(Expression<Func<TKey, string?>> username, Expression<Func<TKey, string?>> password)
        where TKey : class
    {
        var user = Member(username, secret: false);
        var secret = Member(password, secret: true);
        return new(typeof(TKey), CredentialPlace.Header, [new("Authorization", user, Password: secret)]);
    }

    /// <summary>A key in the query, where the vendor takes it there alone, its member a <c>[Secret]</c> of the record.</summary>
    public static ProviderKey Query<TKey>(string name, Expression<Func<TKey, string?>> value)
        where TKey : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(typeof(TKey), CredentialPlace.Query, [new(name, Member(value, secret: true))]);
    }

    /// <summary>One of the record's own settings, selected as itself (<c>key =&gt; key.Key</c>); where it's the key, a <c>[Secret]</c>.</summary>
    internal static string Member<TKey>(Expression<Func<TKey, string?>> selection, bool secret)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (typeof(TKey).GetCustomAttribute<SettingsAttribute>() is not { KeyOf: not null })
        {
            throw new ArgumentException(ProviderKeyChecks.NotAKey.Format(typeof(TKey).Name), nameof(selection));
        }
        if (selection.Body is not MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on } || on != selection.Parameters[0]
            || !Positional(typeof(TKey)).Contains(property.Name))
        {
            throw new ArgumentException(ProviderKeyChecks.NotAMember.Format(typeof(TKey).Name, selection), nameof(selection));
        }
        if (secret && !Secret(typeof(TKey), property.Name))
        {
            throw new ArgumentException(ProviderKeyChecks.Unsecret.Format(typeof(TKey).Name, property.Name), nameof(selection));
        }
        return property.Name;
    }

    private static bool Secret(Type record, string member) => record.GetProperty(member)!.IsDefined(typeof(SecretAttribute), inherit: false);

    /// <summary>A settings record's settings: its primary constructor's parameters, as its registration binds them.</summary>
    private static HashSet<string> Positional(Type record) =>
        [.. record.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.Name!).Where(n => record.GetProperty(n) is not null)];

    /// <summary>
    /// What goes on the wire, made from the record's bound values: each part there and more than whitespace, a header's
    /// carrying no control character, a Basic pair one RFC 7617 can carry. Refused by its member's name, never its value.
    /// </summary>
    internal IReadOnlyList<CredentialPart> Made(IReadOnlyDictionary<string, object?> values)
    {
        string Read(string member) => values.GetValueOrDefault(member) is string { } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : throw new InvalidOperationException(ProviderKeyChecks.Unmade.Format(Record.Name, member, "it's unset"));
        var made = new CredentialPart[Parts.Count];
        for (var i = 0; i < made.Length; i++)
        {
            var part = Parts[i];
            var value = Read(part.Member);
            if (part.Password is { } member)
            {
                var password = values.GetValueOrDefault(member) as string ?? "";
                if (Basic(value, password) is { } why)
                {
                    throw new InvalidOperationException(ProviderKeyChecks.Unmade.Format(Record.Name, $"{part.Member} and {member}", $"their Basic {why}"));
                }
                made[i] = new(part.Name, $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{value}:{password}"))}");
                continue;
            }
            if (Place == CredentialPlace.Header && value.Any(c => char.IsControl(c) && c != '\t'))
            {
                throw new InvalidOperationException(ProviderKeyChecks.Unmade.Format(Record.Name, part.Member, "it holds a control character, which a header can't carry"));
            }
            made[i] = new(part.Name, part.Prefix + value);
        }
        return made;
    }

    private static string? Basic(string username, string password) =>
        username.Contains(':', StringComparison.Ordinal) ? "username holds a colon, which ends it"
        : username.Any(char.IsControl) ? "username holds a control character"
        : password.Any(char.IsControl) ? "password holds a control character"
        : null;

    /// <summary>Where it goes, to name in a refusal: its headers' names or its query parameter's, never a value.</summary>
    internal string Where => Place == CredentialPlace.Query ? $"the query's {Parts[0].Name}" : string.Join(" and ", Parts.Select(p => p.Name));

    public override string ToString() => $"{Record.Name}'s key, in {Where}";
}

/// <summary>
/// A provider's registration that reads a key record: its key's placement, or (null) its client-credentials client, whose
/// <paramref name="Client"/> members (its id and secret) each exchange sends.
/// </summary>
internal sealed record KeyRegistration(ProviderRegistration Provider, Type Record, ProviderKey? Key, IReadOnlyList<string>? Client = null);

/// <summary>
/// The providers' keys: which this process may send, so the start asks for those alone (<see cref="IProviderKeys"/>), and each
/// read from its record's bound values as a send that reaches the vendor is handed over.
/// </summary>
internal sealed class ProviderKeys(IServiceProvider services) : IProviderKeys
{
    private readonly Lazy<IReadOnlyList<KeyRegistration>> _registrations = new(() => [.. services.GetServices<KeyRegistration>()]);
    private readonly Lazy<ProviderDev?> _dev = new(services.GetService<ProviderDev>);
    private readonly Dictionary<string, Uri?> _registered = new(StringComparer.Ordinal);

    public bool? Needs(Type record) => _registrations.Value.Where(r => r.Record == record).ToList() is { Count: > 0 } reading
        ? reading.Any(r => Reaches(r.Provider))
        : null;

    public bool Registers(Type client) => services.GetServices<ProviderRegistration>().Any(p => p.Client == client);

    public IReadOnlyList<string> AnsweredUnkeyed => [.. services.GetServices<ProviderRegistration>()
        .Where(p => p.Owner is null && !Reaches(p) && !_registrations.Value.Any(r => r.Provider == p))
        .Select(p => p.Name)];

    /// <summary>
    /// Whether <paramref name="provider"/>'s key is sent here: anywhere but where Development answers each send itself, and the
    /// sandbox, for a provider it stands in for or captures any send of, which no credential of its reaches.
    /// </summary>
    public bool Reaches(ProviderRegistration provider) => _dev.Value is not { } dev || (!dev.InProcess(provider) && !dev.Captures(provider));

    /// <summary>Whether <paramref name="endpoint"/> is a token endpoint whose client is read from its provider's key record.</summary>
    public bool ReadsClient(ProviderRegistration endpoint) =>
        endpoint.Owner is { } owner && _registrations.Value.Any(r => r.Key is null && r.Provider.Name == owner);

    /// <summary>The key a send of <paramref name="provider"/> carries, or null where its registration reads none.</summary>
    public ProviderKey? Of(ProviderRegistration provider) => _registrations.Value.FirstOrDefault(r => r.Provider == provider)?.Key;

    /// <summary>A key record's values as bound, or the refusal that names what it lacks.</summary>
    public IReadOnlyDictionary<string, object?> Values(Type record) =>
        services.GetServices<BoundSettings>().FirstOrDefault(b => b.Record.Type == record)?.Key()
        ?? throw new InvalidOperationException(ProviderKeyChecks.Unbound.Format(record.Name));

    /// <summary>The provider's address as its registration made it: the one origin its key goes to.</summary>
    public Uri? Registered(ProviderRegistration provider)
    {
        lock (_registered)
        {
            if (!_registered.TryGetValue(provider.Name, out var address))
            {
                address = provider.Address?.Invoke(services);
                _registered[provider.Name] = address;
            }
            return address;
        }
    }
}

/// <summary>A key as one attempt carries it: put on as it leaves, taken off again before control returns to any handler.</summary>
internal sealed class PlacedKey(ProviderKey key, Func<IReadOnlyList<CredentialPart>> made)
{
    private Uri? _before;
    private IReadOnlyList<CredentialPart>? _parts;

    /// <summary>Read from the record and put on: what fails in it leaves nothing on the request.</summary>
    public void Place(HttpRequestMessage request)
    {
        var parts = _parts = made();
        if (key.Place == CredentialPlace.Query)
        {
            _before = request.RequestUri!;
            var (name, value) = parts[0];
            var query = $"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}";
            request.RequestUri = new UriBuilder(_before) { Query = _before.Query.Length > 1 ? $"{_before.Query[1..]}&{query}" : query }.Uri;
            return;
        }
        foreach (var (name, value) in parts)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }
    }

    public void Unplace(HttpRequestMessage request)
    {
        if (_parts is not { } parts)
        {
            return;
        }
        if (key.Place == CredentialPlace.Query)
        {
            if (_before is { } before)
            {
                request.RequestUri = before;
            }
            return;
        }
        foreach (var name in parts.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            request.Headers.Remove(name);
        }
    }
}

/// <summary>
/// The transport of a provider Development answers itself: nothing reaches it, by Levee's order of things, and what would is
/// refused, so a send of a captured provider can't leave by a path no one foresaw.
/// </summary>
internal sealed class AnsweredInProcess(string provider) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException(ProviderKeyChecks.ReachedTransport.Format(provider));
}

/// <summary>Each needed key, made once as the Host starts: a value no send could carry is named then, by its member, never its value.</summary>
internal sealed class ProviderKeysAtStart : ILeveeStartCheck
{
    public static readonly ProviderKeysAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var keys = services.GetRequiredService<ProviderKeys>();
        var problems = new List<string>();
        foreach (var registration in services.GetServices<KeyRegistration>().Where(r => keys.Reaches(r.Provider)))
        {
            // An unset or unconverted setting is the settings' own check's to name.
            if (services.GetServices<BoundSettings>().FirstOrDefault(b => b.Record.Type == registration.Record) is not { Problems.Count: 0 })
            {
                continue;
            }
            try
            {
                var values = keys.Values(registration.Record);
                if (registration.Key is { } key)
                {
                    _ = key.Made(values);
                }
                // A client member the record may leave out (nullable) would be sent to the token endpoint empty.
                else if (registration.Client?.FirstOrDefault(m => values.GetValueOrDefault(m) is not string { } text || string.IsNullOrWhiteSpace(text)) is { } empty)
                {
                    problems.Add(ProviderKeyChecks.Unmade.Format(registration.Record.Name, empty, "it's unset"));
                }
            }
            catch (InvalidOperationException e)
            {
                problems.Add(e.Message);
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

internal static class ProviderKeyChecks
{
    private const string Area = "Vendor calls";

    public static readonly StartupCheck NotAKey = new(Area,
        "{0} is read as a provider's key, and it isn't one: a key's record says whose it is, so nothing but that provider's sends reads it. "
        + "Fix: mark it [Settings(\"<YourSection>\", KeyOf = typeof(<YourProviderApi>))], the section its keys are under (the provider's other settings' may be the same).");

    public static readonly StartupCheck NotAMember = new(Area,
        "{1} doesn't select one of {0}'s settings as itself: Levee reads the member it names from the record's bound values, never running code of the app's with the key. "
        + "Fix: select the member alone, key => key.<YourKey>.");

    public static readonly StartupCheck Unsecret = new(Area,
        "{0}.{1} is what a provider's key sends, and it isn't a [Secret], so it would print and could be committed. "
        + "Fix: mark it, [property: Secret] string {1}, in {0}'s parameters.");

    public static readonly StartupCheck HeaderUnsendable = new(Area,
        "{0}'s key names the header {1}, which no key goes in: the last handler before the wire takes a trace header off every request, and Host names another site on the vendor's address. "
        + "Fix: the header the vendor reads its key from, ProviderKey.Header<{0}>(\"<Your-Key-Header>\", key => key.<YourKey>).");

    public static readonly StartupCheck HeaderTwice = new(Area,
        "{0}'s key names the header {1} twice: each header carries one part. Fix: name each header once, ProviderKey.Headers<{0}>((\"<Your-Account-Header>\", key => key.<YourAccount>), (\"<Your-Key-Header>\", key => key.<YourKey>)).");

    public static readonly StartupCheck Unmade = new(Area,
        "{0}'s {1} can't be sent as the provider's key: {2}. Fix: set it, in the environment or the secret store the configuration reads (in Development with dotnet user-secrets), "
        + "as the vendor issued it.");

    public static readonly StartupCheck Unbound = new(Area,
        "{0} is read as a provider's key, and no registration of the app's binds it: its project's generated registration binds each settings record. "
        + "Fix: compose the project that declares it, services.AddLeveeOperations(configuration), as every root that composes the app does.");

    public static readonly StartupCheck KeyedTwice = new(Area,
        "{0}'s key is registered twice: a provider's own sends carry one key. Fix: call AddLeveeKey once, where its typed client is registered.");

    public static readonly StartupCheck KeyOfAnother = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and it's registered for {2}: a key is one provider's, so another's sends never carry it. "
        + "Fix: give {2} a key record of its own, [Settings(\"<YourSection>\", KeyOf = typeof({2}))], or register this one where {1} is.");

    public static readonly StartupCheck KeyBesideTokens = new(Area,
        "{0}'s own sends are authenticated by AddLeveeKey and by {1}, and they carry one credential. Fix: keep the one the vendor documents, "
        + "AddLeveeKey for a key it issues, {1} for a token it exchanges or a user's grant.");

    public static readonly StartupCheck EndpointKeyed = new(Area,
        "{0} sends to tenants' endpoints, where nothing of the platform's goes: a provider's key would reach a host a tenant chose. "
        + "Fix: authenticate each send by its endpoint's own credential, ProviderCredential.Signed([<yourEndpoint>.<YourSecret>], c => c.<YourSecret>), or a credential sealed on the endpoint's row.");

    public static readonly StartupCheck KeyAsAddress = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and {2} reads {3} from it: what every send needs (an address) is read wherever the provider is, so a key record holds the key alone. "
        + "Fix: keep {3} in the provider's settings record, [Settings(\"<YourSection>\")] internal sealed record <YourProviderSettings>(Uri Url), the key in its own under the same section.");

    public static readonly StartupCheck KeyOfAGrant = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and AddLeveeAuthorizationCode reads it: a grant's client is read wherever a user consents or a grant is refreshed, and its provider is never answered in Development. "
        + "Fix: keep the client in the provider's settings record, AddLeveeAuthorizationCode<YourProviderSettings>(s => new AuthorizationCodeClient(s.<YourTokenUrl>, s.<YourClientId>, s.<YourClientSecret>, s.<YourRedirectUrl>)).");

    public static readonly StartupCheck KeyOfACallback = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and AddLeveeClientCredentials hands it to a function of the app's, which could keep the secret. "
        + "Fix: name its members, AddLeveeClientCredentials<YourProviderSettings, {0}>(s => s.<YourTokenUrl>, key => key.<YourClientId>, key => key.<YourClientSecret>).");

    public static readonly RunTimeCheck KeyTaken = new(Area,
        "{0} {1} carries the provider's key in {2}, and the request has it already (a handler's, or the action's own WithHeader or WithQuery): the vendor would read two. "
        + "Fix: take the provider's key off what the handler or the action sets; it goes on every send that reaches the vendor.");

    public static readonly RunTimeCheck KeyMoved = new(Area,
        "{0} {1} is addressed to {2}, and its key goes only to the address its registration made, {3}: a configuration of the client after its registration's moved it. "
        + "Fix: set the address in AddLeveeProvider's own configure, or the settings record it reads, never on the client after.");

    public static readonly RunTimeCheck ReachedTransport = new(Area,
        "{0} is answered in Development without its vendor, and a send of it reached its transport, which sends nothing: it's refused. "
        + "Fix: none in the app; report it, with the send's trace, as a bug of Levee's.");

    public static readonly StartupCheck TokenHandled = new(Area,
        "{0}'s token endpoint takes a handler of the app's, {1}, and its client is read from a key record: the handler would see the client's secret. "
        + "Fix: remove the handler from {0}'s token client; Levee sends the exchange itself.");
}
