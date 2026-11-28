using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// What the application needs from outside it: data, a vendor, a store. Declared in Application, where handlers depend on
/// it and nothing else does I/O; implemented in an Adapter project by an <see cref="AdapterAttribute"/> class, bound by the
/// Host's generated composition. A repository (<see cref="IRepository{TAggregate}"/>) is a port without the attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class PortAttribute : Attribute
{
    /// <summary>
    /// The setting whose value names the adapter that serves this port (<c>Providers:HomePrices</c> = <c>s3</c>), so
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
}

/// <summary>
/// The named adapters of a set (<see cref="PortAttribute.Many"/>), each made only when it's asked for: what a router over
/// them takes (a launcher per workbench, by configuration), instead of locating services.
/// </summary>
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
            : throw new KeyNotFoundException($"No {typeof(TPort).Name} adapter is named '{name}': {string.Join(", ", names)}.");
}

/// <summary>
/// Called by the generated composition for every port bound by a setting. The setting is read as the port is first resolved,
/// so a process that never uses a port (a Tool reusing the app's composition) needn't set it; a Host checks every one as it
/// starts.
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class PortSelection
{
    /// <returns>The configured adapter's name, one of <paramref name="adapters"/>; <paramref name="fallback"/> when the setting isn't set.</returns>
    internal static string Select(IConfiguration? configuration, string setting, string port, IReadOnlyCollection<string> adapters, string? fallback = null)
    {
        if (configuration is null && fallback is null)
        {
            throw new InvalidOperationException($"{port} is chosen by the setting {setting}: pass the configuration to AddLeveeOperations.");
        }
        var value = configuration?[setting]?.Trim() is { Length: > 0 } set ? set : fallback;
        return value is not null && adapters.Contains(value)
            ? value
            : throw new InvalidOperationException(
                $"{setting} chooses the adapter for {port}: one of {string.Join(", ", adapters)}, not {(string.IsNullOrEmpty(value) ? "nothing" : $"'{value}'")}.");
    }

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
        var choice = new PortChoice(configuration, setting, port, [.. adapters.Keys], fallback);
        var selected = new Lazy<string>(choice.Select);
        var value = configuration?[setting]?.Trim() is { Length: > 0 } set ? set : fallback;
        // A setting that names no adapter fails as the port resolves, whatever lifetime it's registered with.
        var lifetime = value is not null && adapters.TryGetValue(value, out var chosen) ? chosen : AdapterLifetime.Scoped;
        services.AddSingleton(choice);
        services.Add(new ServiceDescriptor(typeof(TPort), provider => provider.GetRequiredKeyedService<TPort>(selected.Value), lifetime switch
        {
            AdapterLifetime.Singleton => ServiceLifetime.Singleton,
            AdapterLifetime.Transient => ServiceLifetime.Transient,
            _ => ServiceLifetime.Scoped,
        }));
    }
}

/// <summary>A port's setting, as <see cref="PortSelection.Bind"/> recorded it: what a Host's start checks.</summary>
internal sealed record PortChoice(IConfiguration? Configuration, string Setting, string Port, IReadOnlyCollection<string> Adapters, string? Fallback)
{
    public string Select() => PortSelection.Select(Configuration, Setting, Port, Adapters, Fallback);

    /// <summary>
    /// What every port's setting gets wrong, checked as a Host starts. A Tool's start checks none: it binds only what it uses,
    /// each checked as it resolves, so one reusing the app's composition needn't set what it never uses.
    /// </summary>
    public static IReadOnlyList<string> Problems(IEnumerable<PortChoice> choices, System.Reflection.Assembly? entry)
    {
        if (entry?.GetCustomAttributes(typeof(LeveeRoleAttribute), false) is [LeveeRoleAttribute { Role: "Tool" }])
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
