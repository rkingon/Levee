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
    Shape = "A record of them marked [Settings(\"Section\")], its parameters the settings (nullable or defaulted where the app can do without one, [property: Secret] on a key, partial when it holds one), in Application if a handler takes it, in the Adapter project if an adapter does; taken by constructor, never IConfiguration or IOptions.",
    Index = "`[Settings(\"Section\")]` on a sealed record, taken by constructor",
    Doc = "docs/shape.md#Settings")]
public sealed class SettingsAttribute(string section) : Attribute
{
    public string Section { get; } = section;

    /// <summary>
    /// The adapter of this project that needs it, where a port's setting chooses among several or a set's offers some: the
    /// record is bound and checked only where that adapter is the one chosen, or offered (<see cref="PortAttribute.OfferedBy"/>),
    /// so a deployment that doesn't use the vendor needn't set its key.
    /// </summary>
    public Type? Adapter { get; set; }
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
            services.AddSingleton(record.Type, provider => bound.Value(provider));
            if (record.Chosen)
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
    private readonly Lazy<(object? Value, IReadOnlyList<(string Key, string Line)> Problems)> _bound = new(() => Bind(record, configuration));

    public SettingsRecord Record { get; } = record;

    public bool HasConfiguration { get; } = configuration is not null;

    /// <summary>Each key that's unset or doesn't convert, with the line that says so.</summary>
    public IReadOnlyList<(string Key, string Line)> Problems => _bound.Value.Problems;

    /// <summary>The record as bound, or null where it doesn't hold.</summary>
    public object? Bound => _bound.Value.Value;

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
            ? Problem([this])
            : string.Join(" ", Configured.Problems(provider, entry, overrides: false)));
    }

    /// <summary>
    /// Every problem of every record, as one message: a Host's start names them all at once, never one key at a time. None in a
    /// Tool, which checks its own as it composes and the rest only as it resolves them.
    /// </summary>
    public static string? Problem(IEnumerable<BoundSettings> settings, Assembly? entry) => LeveeRoleAttribute.IsTool(entry) ? null : Problem(settings);

    public static string? Problem(IEnumerable<BoundSettings> settings)
    {
        // An unchosen adapter's record is registered, so whatever takes it resolves, but nothing here needs it set.
        var all = settings.Where(s => s.Record.Chosen).ToList();
        // Without a configuration a record still binds what it can do without; one that needs a setting needs the configuration.
        var unconfigured = all.Where(s => !s.HasConfiguration && s.Problems.Count > 0).Select(s => s.Record.Type.Name).ToList();
        var problems = all.Where(s => s.HasConfiguration).SelectMany(s => s.Problems).ToList();
        return (unconfigured.Count, problems.Count) switch
        {
            (0, 0) => null,
            (> 0, _) => SettingsChecks.NoConfiguration.Format(string.Join(", ", unconfigured)),
            // The fix names a key the app lacks, in both its forms.
            _ => SettingsChecks.Unset.Format(string.Concat(problems.Select(p => "\n  " + p.Line)), problems[0].Key, Variable(problems[0].Key)),
        };
    }

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    private static (object? Value, IReadOnlyList<(string Key, string Line)> Problems) Bind(SettingsRecord record, IConfiguration? configuration)
    {
        var values = new object?[record.Members.Count];
        var problems = new List<(string Key, string Line)>();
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
                    problems.Add((key, $"{where}: unset"));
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
                : $"{where}: '{text}' isn't {Expected(member.Type)}"));
        }
        return problems.Count > 0 ? (null, problems) : (record.Make(values), problems);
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
        return [.. PortChoice.Problems(provider.GetServices<PortChoice>(), entry),
            .. LeveeRoleAttribute.IsTool(entry) ? [] : provider.GetServices<PortOffer>().Select(o => o.Problem()).OfType<string>(),
            .. BoundSettings.Problem(settings, entry) is { } problem ? [problem] : Array.Empty<string>(),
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

    public static readonly StartupCheck NoConfiguration = new(Area,
        "{0} read their settings from the configuration, but AddLeveeOperations was passed none. Fix: pass it, "
        + "services.AddLeveeOperations(builder.Configuration), as every root that composes the app does.");
}
