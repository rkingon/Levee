using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A module of Levee's own: a package of Levee's (its schema, its services, its options) composed into an app by one
/// reference, as an app's own module is. Only Levee's packages derive one: they ship in lockstep with it and reach what it
/// keeps internal, so no contract has to hold across releases. An app never names one: the composition root's generated
/// <c>LeveeComposition.Modules</c> lists those it composes.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class LeveeModule
{
    internal LeveeModule()
    {
    }

    /// <summary>Its name, as its package's <see cref="LeveeModuleAttribute"/> declares it.</summary>
    internal virtual string Name => Declared.Name;

    /// <summary>Its schema's version, as its package declares it; 0 for a module with no schema.</summary>
    internal virtual int SchemaVersion => Declared.Schema;

    /// <summary>The ports of Levee's core it provides, as its package declares them.</summary>
    internal virtual IReadOnlyList<Type> Provides => Declared.Provides;

    // The attribute is the one source: the generator reads the same constants at build, with no module code run.
    private LeveeModuleAttribute Declared => GetType().Assembly.GetCustomAttributes<LeveeModuleAttribute>().SingleOrDefault(a => a.Module == GetType())
        ?? throw new InvalidOperationException($"{GetType().FullName} is a Levee module its assembly doesn't declare with [assembly: LeveeModule(typeof({GetType().Name}), ...)].");

    /// <summary>Modules it's installed and registered after where both are composed.</summary>
    internal virtual IReadOnlyList<string> After => [];

    /// <summary>Modules it can't work without: a composition without one is refused, and it follows each.</summary>
    internal virtual IReadOnlyList<string> Requires => [];

    /// <summary>The logins its configuration names for a drain's role, which the owner grants as one (<see cref="LeveeOwnerPlan"/>).</summary>
    internal virtual IEnumerable<string> DrainLogins(LeveeOptions options) => [];

    /// <summary>Its services, as the composition registers it once, after the app's options are configured.</summary>
    internal virtual void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
    }
}

/// <summary>
/// Declares the Levee module a package holds, read by the generator in each composition root that references the package:
/// its type, its name, its schema's version (0 for none), and the ports of Levee's core it provides, as constants the build
/// reads without running its code. Written by Levee's own packages; an app's is the generator's (LEVEE020).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeModuleAttribute(Type module, string name, int schema = 0) : Attribute
{
    internal Type Module { get; } = module;

    internal string Name { get; } = name;

    internal int Schema { get; } = schema;

    /// <summary>
    /// The ports of Levee's core the module provides (<c>Provides = [typeof(IInvitations)]</c>): what core and the generator ask
    /// for where something needs one composed, never its name.
    /// </summary>
    public Type[] Provides { get; set; } = [];
}

/// <summary>
/// A port of Levee's core a module of Levee's own provides, and the package that composes it: what the build names where an
/// app takes the port and composes no provider of it (LEVEE235). Each module's <c>Provides</c> agrees with it, as a test holds.
/// </summary>
[AttributeUsage(AttributeTargets.Interface)]
internal sealed class ProvidedByModuleAttribute(string package) : Attribute
{
    public string Package { get; } = package;
}

/// <summary>
/// A module of Levee's own configured on <see cref="LeveeOptions"/>: its extension's name and the package declaring it, which
/// the build names where an app calls it with the package unreferenced (LEVEE235). Each module's extensions agree with it, as
/// a test holds.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
internal sealed class ModuleOptionsAttribute(string method, string package) : Attribute
{
    public string Method { get; } = method;

    public string Package { get; } = package;
}

/// <summary>
/// Generated: a Levee module the composition root composes, by name and schema version, and the ports it provides, which the
/// CLI reads from its build.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeComposedModuleAttribute(string name, int schema, params Type[] provides) : Attribute
{
    internal string Name { get; } = name;

    internal int Schema { get; } = schema;

    internal Type[] Provides { get; } = provides;
}

/// <summary>
/// Declares the Host side of the Levee module named <paramref name="module"/>: what only a Host serves (its endpoints, its
/// authentication, its middleware), referenced by a Host, which activates it with the package's <c>Add…</c> and maps it with its
/// <c>Map…</c> (LEVEE196), its module composed (LEVEE198); a Tool may reference it too, for the module's owner verbs, and
/// nothing else may (LEVEE002). Written by Levee's own packages.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeModuleHostAttribute(string module) : Attribute
{
    internal string Module { get; } = module;
}

/// <summary>
/// The options a Levee module is configured with in code, where the app composes its operations
/// (<c>AddLeveeOperations(configuration, o => o.&lt;Module&gt;(...))</c>): one instance per type, kept on <see cref="LeveeOptions"/>
/// and read by the module as it registers. Derived by Levee's own modules alone.
/// </summary>
public abstract class LeveeModuleOptions
{
    internal LeveeModuleOptions(string module) => Module = module;

    /// <summary>The module these configure, by name.</summary>
    internal string Module { get; }
}

/// <summary>The Levee modules a Host composes, in the order they're installed and registered.</summary>
internal sealed class ComposedModules
{
    public ComposedModules(IEnumerable<LeveeModule> modules) => All = Ordered([.. modules]);

    public IReadOnlyList<LeveeModule> All { get; }

    /// <summary>Whether a composed module provides <typeparamref name="TPort"/>.</summary>
    public bool Provides<TPort>() => All.Any(m => m.Provides.Contains(typeof(TPort)));

    /// <summary>
    /// Each module after those it follows, else by name: the same order wherever it's made, the schema's install and the
    /// registration alike. A missing requirement, two modules of one name, or a cycle is refused.
    /// </summary>
    public static IReadOnlyList<LeveeModule> Ordered(IReadOnlyList<LeveeModule> modules)
    {
        foreach (var named in modules.GroupBy(m => m.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            throw new InvalidOperationException(ModuleChecks.Twice.Format(named.Key, string.Join(", ", named.Select(m => m.GetType().Assembly.GetName().Name))));
        }
        var byName = modules.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (module.Requires.FirstOrDefault(r => !byName.ContainsKey(r)) is { } missing)
            {
                throw new InvalidOperationException(ModuleChecks.Unrequired.Format(module.Name, missing));
            }
        }
        List<LeveeModule> ordered = [];
        HashSet<string> placed = new(StringComparer.Ordinal);
        HashSet<string> visiting = new(StringComparer.Ordinal);
        void Place(LeveeModule module)
        {
            if (placed.Contains(module.Name))
            {
                return;
            }
            if (!visiting.Add(module.Name))
            {
                throw new InvalidOperationException(ModuleChecks.Cycle.Format(string.Join(", ", visiting.Order(StringComparer.Ordinal))));
            }
            foreach (var before in module.Requires.Concat(module.After).Where(byName.ContainsKey).Order(StringComparer.Ordinal))
            {
                Place(byName[before]);
            }
            visiting.Remove(module.Name);
            placed.Add(module.Name);
            ordered.Add(module);
        }
        foreach (var module in modules.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            Place(module);
        }
        return ordered;
    }
}

/// <summary>
/// Work of a Levee package's that needs the modules the app composes, whichever of the two is registered first: run as the
/// composition registers them, or at once where it already has.
/// </summary>
internal static class ModuleRendezvous
{
    public static void When(IServiceCollection services, Action<ComposedModules> act)
    {
        if (services.Select(d => d.ImplementationInstance).OfType<ComposedModules>().FirstOrDefault() is { } composed)
        {
            act(composed);
            return;
        }
        services.AddSingleton(new Pending(act));
    }

    /// <summary>Each package's work that waited for the composition, run once it has registered every module.</summary>
    public static void Composed(IServiceCollection services, ComposedModules composed)
    {
        foreach (var pending in services.Select(d => d.ImplementationInstance).OfType<Pending>().ToList())
        {
            pending.Act(composed);
        }
    }

    internal sealed record Pending(Action<ComposedModules> Act);
}

internal static class ModuleChecks
{
    private const string Area = "Modules";

    public static readonly StartupCheck ComposedTwice = new(Area,
        "AddLeveeOperations ran twice on one Host's services, so Levee's modules would be composed twice, each time with other options. "
        + "Fix: call AddLeveeOperations once, where the app composes; a test's own operations go through AddLeveeTestOperations.");

    public static readonly StartupCheck Twice = new(Area,
        "{1} each declare Levee's module {0}, and a module is composed once. Fix: reference one of them, every Levee package at the same release.");

    public static readonly StartupCheck Unrequired = new(Area,
        "Levee's module {0} needs Levee's module {1}, which the app doesn't compose. Fix: reference {1}'s package beside {0}'s, from the project that declares the app's context.");

    public static readonly StartupCheck Cycle = new(Area,
        "Levee's modules {0} each follow another of them, so none can be installed first. Fix: reference every Levee package at the same release.");

    public static readonly StartupCheck NoPlan = new(Area,
        "The services hold no composition of the app's, so there's no owner's plan to read: the drains its Hosts declare are unknown. "
        + "Fix: call the app's registration first, as a Host does, new ServiceCollection().Add<YourApp>(configuration, environment), then LeveeOwnerPlan.Of(services).");

    public static readonly StartupCheck OptionsUncomposed = new(Area,
        "{0} configures Levee's module {1}, which the app doesn't compose, so nothing would read it. "
        + "Fix: reference {2} from the project that declares the app's context, or take the call that configures it out of AddLeveeOperations.");
}

/// <summary>
/// What a module's operation in the catalog is held to as the dispatcher is first resolved: its module composed (a test's own
/// catalog parts included), and the handler the container resolves for it the module's own, registered as its package declares
/// it handles it, whatever the Host registered after composing.
/// </summary>
internal static class ModuleOperations
{
    /// <summary>The registration the container resolves <paramref name="service"/> from: its last closed one, else its last open generic one.</summary>
    private static ServiceDescriptor? Resolved(ComposedRegistrations? registrations, Type service) =>
        registrations?.Services.LastOrDefault(d => d.ServiceType == service && !d.IsKeyedService)
        ?? registrations?.Services.LastOrDefault(d => service.IsGenericType && d.ServiceType == service.GetGenericTypeDefinition() && !d.IsKeyedService);

    public static IEnumerable<string> Problems(OperationCatalog catalog, ComposedModules? composed, ComposedRegistrations? registrations)
    {
        foreach (var operation in catalog.All.Where(o => o.Module is not null))
        {
            if (composed?.All.FirstOrDefault(m => m.Name == operation.Module) is not { } module)
            {
                yield return ModuleOperationChecks.Uncomposed.Format(operation.Name, operation.Module);
                continue;
            }
            var assembly = module.GetType().Assembly;
            var handler = (operation.Streams ? typeof(ISubscriptionHandler<,>) : typeof(IOperationHandler<,>)).MakeGenericType(operation.InputType, operation.ResultType);
            // The one the dispatcher resolves: the last unkeyed registration, as GetRequiredService<T>() takes it; for a
            // subscription, a resumable handler first, as the dispatcher prefers it.
            var registered = (operation.ResumableHandler is { } resumable ? Resolved(registrations, resumable) : null) ?? Resolved(registrations, handler);
            if (registered?.ImplementationType?.Assembly != assembly
                || !assembly.GetCustomAttributes<LeveeHandlesAttribute>().Any(h => h.Operation == operation.InputType))
            {
                yield return ModuleOperationChecks.Unhandled.Format(operation.Name, assembly.GetName().Name);
            }
        }
    }
}

/// <summary>The services the composition registered into, read once the container is built: every registration, the Host's after it included.</summary>
internal sealed class ComposedRegistrations(IServiceCollection services)
{
    public IServiceCollection Services { get; } = services;
}

internal static class ModuleOperationChecks
{
    private const string Area = "Modules";

    public static readonly StartupCheck Uncomposed = new(Area,
        "{0} is an operation of Levee's module {1}, which the app doesn't compose, so nothing of the module's handles it. "
        + "Fix: reference {1}'s package from the project that declares the app's context, every Levee package at the same release.");

    public static readonly StartupCheck Unhandled = new(Area,
        "{0} is an operation {1} contributes, and the handler the container resolves for it isn't that module's own (none, or one registered after it), "
        + "so a call would run what the module never declared. Fix: take out the app's registration of a handler for {0}, and reference every Levee package at the same release.");
}

/// <summary>
/// What the owner's deploy step grants for the modules an app composes, read from the very registration its Hosts compose with:
/// each drain's role, by the login its declaration names (<c>d.Login</c>). A login merely present in the settings grants nothing.
/// </summary>
public sealed class LeveeOwnerPlan
{
    private LeveeOwnerPlan(IReadOnlyList<string> drainLogins) => DrainLogins = drainLogins;

    internal static LeveeOwnerPlan None { get; } = new([]);

    /// <summary>Each login a composed module's options name for a drain's role, once, in order.</summary>
    public IReadOnlyList<string> DrainLogins { get; }

    /// <summary>
    /// The plan of the app's registration in <paramref name="services"/>: the Tool calls the Composition's registration on a
    /// collection of its own (<c>new ServiceCollection().Add&lt;YourApp&gt;(configuration, environment)</c>), as a Host does, and
    /// reads it here; nothing is built or started.
    /// </summary>
    public static LeveeOwnerPlan Of(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.Select(d => d.ImplementationInstance).OfType<LeveeOwnerPlan>().SingleOrDefault()
            ?? throw new InvalidOperationException(ModuleChecks.NoPlan.Format());
    }

    internal static LeveeOwnerPlan Of(ComposedModules composed, LeveeOptions options) =>
        new([.. composed.All.SelectMany(m => m.DrainLogins(options)).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.Ordinal)]);
}
