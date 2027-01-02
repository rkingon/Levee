using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A record of settings, its parameters its schema: each read from <c>Section:Parameter</c>, required unless nullable or
/// defaulted, converted to its type, and a <see cref="SecretAttribute"/> one never printed. The project's generated
/// registration binds it and registers it as itself, so whatever needs it takes the record by constructor; every record is
/// checked as a Host starts, every problem named at once.
/// </summary>
/// <param name="section">The configuration section its keys are under: <c>Acme</c> reads <c>Acme:Key</c>, <c>Acme__Key</c> in the environment.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("Settings: a vendor's address and key, a limit, a feature's switch",
    Shape = "A record marked [Settings(\"Section\")] where it's taken, by constructor: never IConfiguration or IOptions.",
    Index = "`[Settings(\"Section\")]` on a sealed record, taken by constructor",
    Doc = "docs/providers.md#Its settings")]
public sealed class SettingsAttribute(string section) : Attribute
{
    public string Section { get; } = section;

    /// <summary>
    /// The adapter of this project that needs it, where a port's setting chooses among several or a set's offers some: the
    /// record is bound and checked only where that adapter is the one chosen, or offered (<see cref="PortAttribute.OfferedBy"/>),
    /// so a deployment that doesn't use the vendor needn't set its key.
    /// </summary>
    public Type? Adapter { get; set; }

    /// <summary>
    /// The provider (its typed client, marked <c>[Provider]</c>) whose key this record is: read only by that provider's
    /// registration (<c>AddLeveeKey</c>, <c>AddLeveeClientCredentials</c>) and put on its sends that reach the vendor, never
    /// taken by constructor (LEVEE270). Where Development answers every send of the provider itself, it's neither bound nor
    /// asked for. It may share its section with the provider's other settings, its keys its own.
    /// </summary>
    public Type? KeyOf { get; set; }
}

/// <summary>Generated: one per settings record in the assembly, with the keys of its secrets, which no committed file may set (LEVEE037).</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeSettingsAttribute(string section, params string[] secrets) : Attribute
{
    public string Section { get; } = section;

    public IReadOnlyList<string> Secrets { get; } = secrets;
}

/// <summary>Generated: one parameter of a settings record, as its registration binds it.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class Setting(string name, Type type, bool required, bool secret, object? fallback = null)
{
    internal string Name { get; } = name;

    /// <summary>What it's converted to: a nullable value type's underlying type.</summary>
    internal Type Type { get; } = type;

    internal bool Required { get; } = required;

    internal bool Secret { get; } = secret;

    /// <summary>The parameter's default, taken when it isn't set.</summary>
    internal object? Fallback { get; } = fallback;
}

/// <summary>
/// Generated: a settings record, its members, and how it's made from their values. Not <paramref name="chosen"/>, it's the
/// settings of an adapter its port's setting didn't choose: nothing here needs it, so it's neither bound nor checked.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SettingsRecord(Type type, string section, IReadOnlyList<Setting> members, Func<object?[], object> make, bool chosen = true)
{
    internal bool Chosen { get; } = chosen;

    internal Type Type { get; } = type;

    internal string Section { get; } = section;

    internal IReadOnlyList<Setting> Members { get; } = members;

    internal Func<object?[], object> Make { get; } = make;

    /// <summary>The provider whose key it is (<see cref="SettingsAttribute.KeyOf"/>): bound only where that provider's sends may reach its vendor.</summary>
    public Type? KeyOf { internal get; init; }
}

/// <summary>Called by the generated registration of every assembly that declares a <see cref="SettingsAttribute"/> record.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SettingsBinding
{
    /// <summary>
    /// Registers each record as itself, bound from <paramref name="configuration"/> as it's first resolved. A Tool's own are
    /// checked here, since it has no start of a Host's to wait for.
    /// </summary>
    public static void Add(IServiceCollection services, IConfiguration? configuration, params SettingsRecord[] records)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(records);
        var added = new List<BoundSettings>();
        foreach (var record in records)
        {
            // Once per collection, however many roots compose it.
            if (services.Any(d => d.ImplementationInstance is BoundSettings b && b.Record.Type == record.Type))
            {
                continue;
            }
            // One the app registered itself would be what's taken, unchecked: the record's registration is Levee's alone.
            if (services.Any(d => d.ServiceType == record.Type && !d.IsKeyedService))
            {
                throw new InvalidOperationException(SettingsChecks.RegisteredByHand.Format(record.Type.Name, record.Section));
            }
            var bound = new BoundSettings(record, configuration);
            services.AddSingleton(bound);
            // A provider's key is read by its registration alone, so no code of the app's holds it where Development needs none.
            services.AddSingleton(record.Type, record.KeyOf is { } provider
                ? _ => throw new InvalidOperationException(SettingsChecks.KeyTaken.Format(record.Type.Name, provider.Name))
                : bound.Value);
            if (record.Chosen && record.KeyOf is null)
            {
                added.Add(bound);
            }
        }
        if (Assembly.GetEntryAssembly() is { } entry && LeveeRoleAttribute.IsTool(entry)
            && BoundSettings.Problem(added.Where(b => b.Record.Type.Assembly == entry)) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
    }
}

/// <summary>A record as this process binds it: once, as it's first resolved or checked.</summary>
internal sealed class BoundSettings(SettingsRecord record, IConfiguration? configuration)
{
    private readonly Lazy<(object? Value, IReadOnlyDictionary<string, object?>? Key, IReadOnlyList<(string Key, string Line, bool Secret)> Problems)> _bound = new(() => Bind(record, configuration));

    public SettingsRecord Record { get; } = record;

    public bool HasConfiguration { get; } = configuration is not null;

    /// <summary>Each key that's unset or doesn't convert, with the line that says so.</summary>
    public IReadOnlyList<(string Key, string Line, bool Secret)> Problems => _bound.Value.Problems;

    /// <summary>The record as bound, or null where it doesn't hold.</summary>
    public object? Bound => _bound.Value.Value;

    /// <summary>The keys of <paramref name="members"/> (every member, where null) that are set to anything: their names alone, never a value.</summary>
    public IReadOnlyList<string> ConfiguredKeys(IEnumerable<string>? members = null) =>
        [.. Record.Members.Where(m => members is null || members.Contains(m.Name, StringComparer.Ordinal))
            .Select(m => $"{Record.Section}:{m.Name}").Where(key => !string.IsNullOrWhiteSpace(configuration?[key]))];

    /// <summary>
    /// The record made with no value of the configuration's: each member <paramref name="value"/> names, or its default, so what
    /// reads a record can be asked what it reads without ever being handed a setting.
    /// </summary>
    public object Probe(Func<Setting, object?> value) =>
        Record.Make([.. Record.Members.Select(m => value(m) ?? m.Fallback ?? (m.Type.IsValueType ? Activator.CreateInstance(m.Type) : null))]);

    /// <summary>
    /// A provider's key as bound, its values by member, or the refusal naming what it lacks: never the record, which nothing
    /// makes, so no code of the app's (an initializer, a getter) runs with the key.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Key()
    {
        if (Record.KeyOf is null)
        {
            throw new InvalidOperationException($"{Record.Type.Name} isn't a provider's key (KeyOf).");
        }
        return _bound.Value.Key ?? throw new InvalidOperationException(Problem([this], Resolved.Instance));
    }

    /// <summary>
    /// The record, or the refusal: a Host's names every setting the process lacks, since a hosted service that takes a record
    /// resolves it before the start's own check runs; a Tool's, this record's alone.
    /// </summary>
    public object Value(IServiceProvider provider)
    {
        if (!Record.Chosen)
        {
            throw new InvalidOperationException(
                $"{Record.Type.Name} holds the settings of an adapter its port's setting didn't choose here, so nothing in this process takes it.");
        }
        if (_bound.Value.Value is { } value)
        {
            return value;
        }
        var entry = Assembly.GetEntryAssembly();
        throw new InvalidOperationException(LeveeRoleAttribute.IsTool(entry)
            ? Problem([this], Resolved.Instance)
            : string.Join(" ", Configured.Problems(provider, entry, overrides: false)));
    }

    /// <summary>
    /// Every problem of every record, as one message: a Host's start names them all at once, never one key at a time. None in a
    /// Tool, which checks its own as it composes and the rest only as it resolves them.
    /// </summary>
    public static string? Problem(IEnumerable<BoundSettings> settings, Assembly? entry, IProviderKeys? keys = null) =>
        LeveeRoleAttribute.IsTool(entry) ? null : Problem(settings, keys);

    /// <param name="settings">Every record the process binds.</param>
    /// <param name="keys">What says whether a provider's key is needed here; with none, nothing reads a key record, so none is checked.</param>
    public static string? Problem(IEnumerable<BoundSettings> settings, IProviderKeys? keys = null)
    {
        // An unchosen adapter's record is registered, so whatever takes it resolves, but nothing here needs it set; nor a
        // provider's key where every send of the provider is answered without its vendor.
        var all = settings.Where(s => s.Record.Chosen && (s.Record.KeyOf is null || keys?.Needs(s.Record.Type) == true)).ToList();
        // Without a configuration a record still binds what it can do without; one that needs a setting needs the configuration.
        var unconfigured = all.Where(s => !s.HasConfiguration && s.Problems.Count > 0).Select(s => s.Record.Type.Name).ToList();
        var problems = all.Where(s => s.HasConfiguration).SelectMany(s => s.Problems).ToList();
        if ((unconfigured.Count, problems.Count) is (0, 0))
        {
            return null;
        }
        if (unconfigured.Count > 0)
        {
            return SettingsChecks.NoConfiguration.Format(string.Join(", ", unconfigured));
        }
        // The fix names a key the app lacks, in both its forms.
        var unset = SettingsChecks.Unset.Format(string.Concat(problems.Select(p => "\n  " + p.Line)), problems[0].Key, Variable(problems[0].Key));
        // Said where it may be so, never as the fix: an unset secret may be an inbound signing secret, which no capture excuses.
        return all.Where(s => s.HasConfiguration && s.Record.KeyOf is null).SelectMany(s => s.Problems).FirstOrDefault(p => p.Secret) is { Key: { } secret }
            && keys?.AnsweredUnkeyed is { Count: > 0 } answered
            ? unset + "\n" + SettingsChecks.KeyShared.Format(secret, string.Join(", ", answered), secret[..secret.LastIndexOf(':')], secret[(secret.LastIndexOf(':') + 1)..])
            : unset;
    }

    /// <summary>A record resolved for what reads it: needed, a provider's key included, since it's being read.</summary>
    private sealed class Resolved : IProviderKeys
    {
        public static readonly Resolved Instance = new();

        public bool? Needs(Type record) => true;

        public bool Registers(Type client) => false;

        public IReadOnlyList<string> AnsweredUnkeyed => [];

        public IReadOnlyList<string> WaysRefused() => [];
    }

    /// <summary>A provider's key record this process chooses, its provider registered here, that no registration of the provider reads.</summary>
    public static IEnumerable<string> Unread(IEnumerable<BoundSettings> settings, IProviderKeys? keys) =>
        settings.Where(s => s.Record is { Chosen: true, KeyOf: { } provider } && keys is not null && keys.Registers(provider) && keys.Needs(s.Record.Type) is null)
            .Select(s => SettingsChecks.KeyUnread.Format(s.Record.Type.Name, s.Record.KeyOf!.Name));

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    private static (object? Value, IReadOnlyDictionary<string, object?>? Key, IReadOnlyList<(string Key, string Line, bool Secret)> Problems) Bind(SettingsRecord record, IConfiguration? configuration)
    {
        var values = new object?[record.Members.Count];
        var problems = new List<(string Key, string Line, bool Secret)>();
        for (var i = 0; i < record.Members.Count; i++)
        {
            var member = record.Members[i];
            var key = $"{record.Section}:{member.Name}";
            var where = $"{key} ({Variable(key)}), {record.Type.Name}.{member.Name}";
            var text = configuration?[key];
            if (string.IsNullOrWhiteSpace(text))
            {
                if (member.Required)
                {
                    problems.Add((key, $"{where}: unset", member.Secret));
                }
                values[i] = member.Fallback;
                continue;
            }
            // Text is kept as written: a password's own spaces are part of it.
            if (Convert(member.Type == typeof(string) ? text : text.Trim(), member.Type) is { } value)
            {
                values[i] = value;
                continue;
            }
            // A secret's value is never written into a message: it would be logged wherever the start's failure is.
            problems.Add((key, member.Secret
                ? $"{where}: isn't {Expected(member.Type)} (it's a secret, so its value isn't shown)"
                : $"{where}: '{text}' isn't {Expected(member.Type)}", member.Secret));
        }
        return problems.Count > 0 ? (null, null, problems)
            : record.KeyOf is null ? (record.Make(values), null, problems)
            : (null, record.Members.Select((m, i) => (m.Name, Value: values[i])).ToDictionary(m => m.Name, m => m.Value, StringComparer.Ordinal), problems);
    }

    private static object? Convert(string text, Type type)
    {
        var invariant = CultureInfo.InvariantCulture;
        if (type.IsEnum)
        {
            // One of its names, as written: Enum.Parse would take a number, or several names joined, as one.
            return Enum.GetNames(type).FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase)) is { } name ? Enum.Parse(type, name) : null;
        }
        return type switch
        {
            _ when type == typeof(string) => text,
            _ when type == typeof(Uri) => Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null,
            _ when type == typeof(bool) => bool.TryParse(text, out var b) ? b : null,
            _ when type == typeof(int) => int.TryParse(text, NumberStyles.Integer, invariant, out var n) ? n : null,
            _ when type == typeof(long) => long.TryParse(text, NumberStyles.Integer, invariant, out var n) ? n : null,
            _ when type == typeof(double) => double.TryParse(text, NumberStyles.Float, invariant, out var d) && double.IsFinite(d) ? d : null,
            _ when type == typeof(decimal) => decimal.TryParse(text, NumberStyles.Number, invariant, out var d) ? d : null,
            _ when type == typeof(TimeSpan) => TimeSpan.TryParse(text, invariant, out var t) ? t : null,
            _ when type == typeof(Guid) => Guid.TryParse(text, out var g) ? g : null,
            _ => null,
        };
    }

    private static string Expected(Type type) => type switch
    {
        { IsEnum: true } => $"one of {string.Join(", ", Enum.GetNames(type))}",
        _ when type == typeof(Uri) => "an absolute URI",
        _ when type == typeof(bool) => "true or false",
        _ when type == typeof(int) || type == typeof(long) => "a whole number",
        _ when type == typeof(double) || type == typeof(decimal) => "a number, written with a '.'",
        _ when type == typeof(TimeSpan) => "a duration, [d.]hh:mm:ss",
        _ when type == typeof(Guid) => "a GUID",
        _ => $"a {type.Name}",
    };
}

/// <summary>What the process is configured with: every port's setting and every settings record, checked together.</summary>
internal static class Configured
{
    public static IReadOnlyList<string> Problems(IServiceProvider provider, Assembly? entry) => Problems(provider, entry, overrides: true);

    // Never resolving each record to find one registered over Levee's from inside a record's own resolution, which that would enter again.
    public static IReadOnlyList<string> Problems(IServiceProvider provider, Assembly? entry, bool overrides)
    {
        var settings = provider.GetServices<BoundSettings>().ToList();
        var keys = provider.GetService<IProviderKeys>();
        // Which keys are needed rests on the providers' ways: a way refused is named alone, never as a key it left unset.
        if (!LeveeRoleAttribute.IsTool(entry) && keys?.WaysRefused() is { Count: > 0 } refused)
        {
            return refused;
        }
        return [.. PortChoice.Problems(provider.GetServices<PortChoice>(), entry),
            .. LeveeRoleAttribute.IsTool(entry) ? [] : provider.GetServices<PortOffer>().Select(o => o.Problem()).OfType<string>(),
            .. BoundSettings.Problem(settings, entry, keys) is { } problem ? [problem] : Array.Empty<string>(),
            .. LeveeRoleAttribute.IsTool(entry) ? [] : BoundSettings.Unread(settings, keys),
            .. overrides && !LeveeRoleAttribute.IsTool(entry) ? Overridden(provider, settings) : []];
    }

    // Registered after Levee's binding (an adapter's setup, a second root's composition), another registration is what's taken.
    private static IEnumerable<string> Overridden(IServiceProvider provider, List<BoundSettings> settings)
    {
        foreach (var bound in settings.Where(b => b.Record.Chosen))
        {
            object? taken;
            try
            {
                taken = provider.GetService(bound.Record.Type);
            }
            catch (InvalidOperationException)
            {
                // Levee's own, refusing: what it lacks is already said.
                continue;
            }
            if (taken is not null && !ReferenceEquals(taken, bound.Bound))
            {
                yield return SettingsChecks.RegisteredByHand.Format(bound.Record.Type.Name, bound.Record.Section);
            }
        }
    }
}

/// <summary>
/// What Levee.Http says of the providers' keys (<see cref="SettingsAttribute.KeyOf"/>): which a send of this process may
/// carry to a vendor, so the start asks for those alone.
/// </summary>
internal interface IProviderKeys
{
    /// <summary>
    /// Whether <paramref name="record"/> is needed: true where a registration reads it for a provider whose sends may reach its
    /// vendor here; false where every one that reads it is answered without its vendor; null where none reads it.
    /// </summary>
    bool? Needs(Type record);

    /// <summary>Whether <paramref name="client"/>, a typed provider client, is registered here.</summary>
    bool Registers(Type client);

    /// <summary>The providers Development answers itself here whose registration reads no key record: a key of theirs is the app's own to say.</summary>
    IReadOnlyList<string> AnsweredUnkeyed { get; }

    /// <summary>What refuses the providers' ways by configuration (Production's refusal first of all), each a startup check's message.</summary>
    IReadOnlyList<string> WaysRefused();
}

internal static class SettingsChecks
{
    private const string Area = "Settings";

    public static readonly StartupCheck Unset = new(Area,
        "The app's settings aren't what their records declare:{0}\nEach is read by its key, or by the environment variable after "
        + "it ({2} for {1}). Fix: set each, in appsettings.json if it isn't a secret; a [Secret] one in the environment or the "
        + "secret store the configuration reads (Key Vault, Secrets Manager), in Development with dotnet user-secrets set {1} "
        + "<YourValue>, never in a committed appsettings file. One the app can do without is nullable in its record, or has a default.");

    public static readonly StartupCheck RegisteredByHand = new(Area,
        "{0} is a settings record, bound from {1} by its project's generated registration, but it's registered by hand too, so "
        + "what's taken would be that one, never checked. Fix: remove the registration; set its keys in the configuration, and in a "
        + "test, set them in the configuration it composes with.");

    public static readonly StartupCheck KeyShared = new(Area,
        "{0} is a secret, and Development answers {1} here without the vendor: if it's only the key of one of those, it's asked for "
        + "because its record is one Levee can't prove only that provider reads (a handler's, or the address's beside it). "
        + "Fix: where it is, move it to a record of its own under the same section, its key unchanged, [Settings(\"{2}\", KeyOf = typeof(<YourProviderApi>))] "
        + "internal sealed partial record <YourProviderKey>([property: Secret] string {3}), sent by the provider's registration, "
        + ".AddLeveeKey(ProviderKey.Bearer<YourProviderKey>(key => key.{3})) in place of the handler that sends it: Development then doesn't ask for it.");

    public static readonly StartupCheck KeyUnread = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and no registration of {1} reads it, so no send carries it. "
        + "Fix: send it where {1} is registered, services.AddLeveeProvider<{1}>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<{0}>(key => key.<YourKey>)) "
        + "(Header, Headers, Basic or Query where the vendor reads it there); or take KeyOf off if it isn't a key.");

    public static readonly RunTimeCheck KeyTaken = new(Area,
        "{0} is {1}'s key (KeyOf = typeof({1})), and something took it from the container: a provider's key is read by its registration alone, "
        + "and put only on the sends that reach the vendor, so Development, which answers {1} itself, never needs it. "
        + "Fix: send it with the provider, services.AddLeveeProvider<{1}>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<{0}>(key => key.<YourKey>)), "
        + "and take what else the code needs (an address, a limit) from a settings record of its own.");

    public static readonly StartupCheck NoConfiguration = new(Area,
        "{0} read their settings from the configuration, but AddLeveeOperations was passed none. Fix: pass it, "
        + "services.AddLeveeOperations(builder.Configuration), as every root that composes the app does.");
}
