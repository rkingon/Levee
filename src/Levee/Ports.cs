using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// What the application needs from outside it: data, a vendor, a store. Declared in Application, where handlers depend on
/// it and nothing else does I/O; implemented in an Adapter project by an <see cref="AdapterAttribute"/> class, bound by the
/// Host's generated composition. A repository (<see cref="IRepository{TAggregate}"/>) is a port without the attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
[Brief("Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name",
    Shape = "A port: an interface in Application marked [Port], named for the need, implemented in an Adapter project. Several, chosen by a setting: [Port(SelectedBy = \"Providers:Name\")], [Adapter(\"name\")] on each.",
    Index = "`[Port]` on an interface in Application, `[Adapter(\"name\")]` on each implementation",
    Doc = "docs/providers.md#A port and its adapters")]
public sealed class PortAttribute : Attribute
{
    /// <summary>
    /// The setting whose value names the adapter that serves this port (<c>Providers:ShippingRates</c> = <c>s3</c>), so
    /// which source answers is configuration, never code. Without it, the port has exactly one adapter.
    /// </summary>
    public string? SelectedBy { get; set; }

    /// <summary>
    /// The adapter that serves this port when <see cref="SelectedBy"/> isn't set: for an optional port, its null object
    /// (<c>"none"</c>), so a deployment that doesn't use it needn't say so.
    /// </summary>
    public string? Default { get; set; }

    /// <summary>
    /// A set, not a choice: every adapter serves it, and the application takes them all (<c>IEnumerable&lt;TPort&gt;</c>):
    /// integrations, channels, modules. Whatever routes among them is the application's.
    /// </summary>
    public bool Many { get; set; }

    /// <summary>
    /// For a set (<see cref="Many"/>) of named adapters: the setting listing those this deployment offers
    /// (<c>Texting:Offered</c> = <c>sandbox, acme</c>, or an array), so one it doesn't offer is neither registered nor asked for
    /// its settings, and <see cref="IAdapters{TPort}"/> names only those offered. Unset, it offers none. A name the set doesn't
    /// have refuses the Host's start. Without it, every adapter of the set is offered everywhere.
    /// </summary>
    public string? OfferedBy { get; set; }

    /// <summary>
    /// Its calls run for minutes outside the platform (a CLI it runs, a build, a model's loop), so it's called only from a process's
    /// long step (<see cref="ProcessContext.LongStepAsync{TPort, T}"/>), outside any transaction, never from an operation's handler
    /// (LEVEE142). Its adapter is the step's own: resolved for the step and disposed as it ends.
    /// </summary>
    public bool RunsLong { get; set; }
}

public enum AdapterLifetime
{
    /// <summary>One per operation, sharing its unit of work. The default.</summary>
    Scoped,

    /// <summary>One per process: a connection held open, a listener, a key.</summary>
    Singleton,

    Transient,
}

/// <summary>
/// Names an adapter of a port that is <see cref="PortAttribute.SelectedBy"/> a setting, or sets its lifetime. An unnamed,
/// scoped adapter needs no attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AdapterAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;

    public AdapterLifetime Lifetime { get; set; } = AdapterLifetime.Scoped;

    /// <summary>
    /// It's handed a sealed credential opened for what isn't an HTTP send (a CLI's environment, a socket's handshake), through
    /// <see cref="ICredentialHandover"/>: trusted with it, as a provider's handlers are with what's on the wire (LEVEE152).
    /// </summary>
    public bool TakesCredentials { get; set; }
}

/// <summary>
/// An adapter's own setup beyond its ports (a provider's typed client, its options, a vendor's SDK): an internal static
/// method of an Adapter project taking the services and the configuration, which the project's generated registration
/// calls wherever the app composes (a Host, a Composition, a Tool, a test), so nothing calls it by hand (LEVEE118).
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
[Brief("An adapter's own setup (a typed client, its options, a vendor's SDK)",
    Shape = "An internal static method in the Adapter project marked [AdapterSetup], taking (IServiceCollection services, IConfiguration configuration), which every composition root's AddLeveeOperations calls: nothing registers its needs by hand.",
    Index = "an internal static `[AdapterSetup]` method in the Adapter project",
    Doc = "docs/providers.md#Its setup")]
public sealed class AdapterSetupAttribute : Attribute;

/// <summary>
/// The named adapters of a set (<see cref="PortAttribute.Many"/>), each made only when it's asked for: what a router over
/// them takes (a launcher per workbench, by configuration), instead of locating services.
/// </summary>
[Brief("Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name",
    Shape = "[Port(Many = true)] with each adapter named ([Adapter(\"ecs\")]), taken as IAdapters<TPort> and asked for one by name, never a service locator; only some offered: [Port(Many = true, OfferedBy = \"<Your:Setting>\")], never a dummy key or nullable setting.",
    Index = "`[Port(Many = true)]`, taken as `IAdapters<TPort>` (a launcher per workbench)",
    Doc = "docs/providers.md#A port and its adapters")]
public interface IAdapters<TPort>
    where TPort : class
{
    IReadOnlyCollection<string> Names { get; }

    /// <summary>The adapter named <paramref name="name"/>; throws naming the others when there's none.</summary>
    TPort Get(string name);
}

/// <summary>Registered by the generated composition for every set with named adapters.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class Adapters<TPort>(IServiceProvider services, IReadOnlyCollection<string> names) : IAdapters<TPort>
    where TPort : class
{
    public IReadOnlyCollection<string> Names => names;

    public TPort Get(string name) =>
        names.Contains(name)
            ? services.GetRequiredKeyedService<TPort>(name)
            : throw new KeyNotFoundException($"No {typeof(TPort).Name} adapter named '{name}' is offered here: {(names.Count == 0 ? "none is" : string.Join(", ", names))}.");
}

/// <summary>
/// Called by the generated composition for every port bound by a setting. The setting is read as the port is first resolved,
/// so a process that never uses a port (a Tool reusing the app's composition) needn't set it; a Host checks every one as it
/// starts.
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class PortSelection
{
    /// <summary>
    /// Whether <paramref name="adapter"/> is the one <paramref name="setting"/> chooses, or may be: with no configuration or no
    /// setting, every adapter is registered, and the port's first resolution (or the Host's start) reports the missing setting.
    /// </summary>
    public static bool Wants(IConfiguration? configuration, string setting, string adapter) =>
        Wants(configuration, setting, adapter, fallback: null);

    /// <summary>As <see cref="Wants(IConfiguration?, string, string)"/>, with <paramref name="fallback"/> chosen when the setting isn't set.</summary>
    public static bool Wants(IConfiguration? configuration, string setting, string adapter, string? fallback) =>
        (configuration?[setting]?.Trim() is { Length: > 0 } set ? set : fallback) is not { } chosen || string.Equals(chosen, adapter, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="setting"/> (or <paramref name="fallback"/>, when it isn't set) names <paramref name="adapter"/>: unlike
    /// <see cref="Wants(IConfiguration?, string, string, string?)"/>, an unset setting chooses none, so an adapter's settings aren't
    /// asked for until the port's own setting, refused first, says which.
    /// </summary>
    public static bool Chooses(IConfiguration? configuration, string setting, string adapter, string? fallback) =>
        (configuration?[setting]?.Trim() is { Length: > 0 } set ? set : fallback) is { } chosen && string.Equals(chosen, adapter, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="setting"/> offers <paramref name="adapter"/> of a set (<see cref="PortAttribute.OfferedBy"/>): none
    /// where it's unset, so a deployment offers only what it says. With no configuration at all, every one may be, as
    /// <see cref="Wants(IConfiguration?, string, string)"/> registers them.
    /// </summary>
    public static bool Offers(IConfiguration? configuration, string setting, string adapter) =>
        configuration is null || Offered(configuration, setting).Contains(adapter);

    /// <summary>
    /// The adapters of <typeparamref name="TPort"/>'s set that <paramref name="setting"/> offers, among <paramref name="adapters"/>
    /// (none where it's unset), recorded for the Host's start to refuse a name the set doesn't have.
    /// </summary>
    public static IReadOnlyCollection<string> Offer<TPort>(IServiceCollection services, IConfiguration? configuration, string setting, string port,
        IReadOnlyCollection<string> adapters)
        where TPort : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(adapters);
        if (configuration is null)
        {
            return adapters;
        }
        var offered = Offered(configuration, setting);
        services.AddSingleton(new PortOffer(setting, port, adapters, offered));
        return [.. adapters.Where(offered.Contains)];
    }

    /// <summary>What <paramref name="setting"/> lists, as text (<c>a, b</c>) or an array.</summary>
    private static HashSet<string> Offered(IConfiguration configuration, string setting)
    {
        var listed = configuration[setting] is { } text && !string.IsNullOrWhiteSpace(text)
            ? text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [.. configuration.GetSection(setting).GetChildren().Select(c => c.Value?.Trim()).OfType<string>().Where(v => v.Length > 0)];
        return new HashSet<string>(listed, StringComparer.Ordinal);
    }

    /// <summary>
    /// Binds <typeparamref name="TPort"/> to the adapter <paramref name="setting"/> names among <paramref name="adapters"/>
    /// (<paramref name="fallback"/> when it isn't set), for as long as that adapter lives. The setting is checked as the port is
    /// first resolved, and recorded for the Host's start to check with the rest.
    /// </summary>
    public static void Bind<TPort>(IServiceCollection services, IConfiguration? configuration, string setting, string port,
        IReadOnlyDictionary<string, AdapterLifetime> adapters, string? fallback)
        where TPort : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(adapters);
        // Read once, here, as the adapters' own registration read it: resolution and the start check agree with what was registered.
        var choice = new PortChoice(configuration is not null, setting, port, [.. adapters.Keys],
            configuration?[setting]?.Trim() is { Length: > 0 } set ? set : fallback);
        var selected = new Lazy<string>(choice.Select);
        // A setting that names no adapter fails as the port resolves, whatever lifetime it's registered with.
        var lifetime = choice.Chosen is { } named && adapters.TryGetValue(named, out var chosen) ? chosen : AdapterLifetime.Scoped;
        services.AddSingleton(choice);
        services.Add(new ServiceDescriptor(typeof(TPort), provider => provider.GetRequiredKeyedService<TPort>(selected.Value), lifetime switch
        {
            AdapterLifetime.Singleton => ServiceLifetime.Singleton,
            AdapterLifetime.Transient => ServiceLifetime.Transient,
            _ => ServiceLifetime.Scoped,
        }));
    }
}

/// <summary>A set's offering, as <see cref="PortSelection.Offer"/> read it.</summary>
internal sealed record PortOffer(string Setting, string Port, IReadOnlyCollection<string> Adapters, IReadOnlySet<string> Offered)
{
    /// <summary>What it names that the set doesn't have, as a Host's start refuses it.</summary>
    public string? Problem() => Offered.Where(o => !Adapters.Contains(o)).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } unknown
        ? $"{Setting} offers {string.Join(", ", unknown.Select(u => $"'{u}'"))} of {Port}, which has no adapter of that name: its adapters are {string.Join(", ", Adapters)}. "
            + $"Fix: list those this deployment offers, each by its name ({Setting} = {string.Join(", ", Adapters.Take(2))}), or leave it unset to offer none."
        : null;
}

/// <summary>
/// A port's setting, as <see cref="PortSelection.Bind"/> read it: <c>Chosen</c> is the adapter it named as the port was bound,
/// or its fallback, not yet checked against the adapters. What a Host's start checks.
/// </summary>
internal sealed record PortChoice(bool Configured, string Setting, string Port, IReadOnlyCollection<string> Adapters, string? Chosen)
{
    /// <returns>The configured adapter's name, one of <see cref="Adapters"/>.</returns>
    public string Select()
    {
        if (!Configured && Chosen is null)
        {
            throw new InvalidOperationException($"{Port} is chosen by the setting {Setting}: pass the configuration to AddLeveeOperations.");
        }
        return Chosen is { } value && Adapters.Contains(value)
            ? value
            : throw new InvalidOperationException(
                $"{Setting} chooses the adapter for {Port}: one of {string.Join(", ", Adapters)}, not {(string.IsNullOrEmpty(Chosen) ? "nothing" : $"'{Chosen}'")}.");
    }

    /// <summary>
    /// What every port's setting gets wrong, checked as a Host starts. A Tool's start checks none: it binds only what it uses,
    /// each checked as it resolves, so one reusing the app's composition needn't set what it never uses.
    /// </summary>
    public static IReadOnlyList<string> Problems(IEnumerable<PortChoice> choices, System.Reflection.Assembly? entry)
    {
        if (LeveeRoleAttribute.IsTool(entry))
        {
            return [];
        }
        var problems = new List<string>();
        foreach (var choice in choices)
        {
            try
            {
                choice.Select();
            }
            catch (InvalidOperationException e)
            {
                problems.Add(e.Message);
            }
        }
        return problems;
    }
}
