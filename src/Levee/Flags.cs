using System.Collections.Frozen;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The app's own flag service (Microsoft.FeatureManagement, OpenFeature, its own) answering whether a <see cref="FlagAttribute"/>
/// is on for a partition. What it answers is the flag's answer everywhere: an operation <see cref="GatedAttribute"/> behind it
/// is refused or admitted and listed by it, and <see cref="IFlags.IsOnAsync{TFlag}"/> reads it. Null leaves the flag to
/// <c>Levee.Plans</c> where the app composes it (the platform's setting for the partition, else its plan's
/// <see cref="PlanAttribute.Flags"/>), and off where it doesn't; one that throws fails the call or the listing that asked,
/// never falls back. Registered where the app's composition registers its admissions, so every process that dispatches has
/// it, and asked as a check is: it decides, and sends, writes or calls nothing for the call.
/// </summary>
[Brief("A feature flag decided by the app's own flag service (FeatureManagement, OpenFeature)",
    Shape = "An internal sealed IFlagSource over the app's flag service, IsOnAsync(flag, partition, ct) answering the [Flag]'s name for the tenant (null to leave it to Levee.Plans), registered in Composition beside the admissions; [Gated] and IFlags read it. Never an IAdmission of the app's gating by hand.",
    Index = "the app's `IFlagSource`, registered in Composition",
    Doc = "docs/plans.md#A flag from the app's own flag service")]
public interface IFlagSource
{
    /// <summary>
    /// Whether <paramref name="flag"/>, the name its <see cref="FlagAttribute"/> declares (<c>exports.csv</c>), is on for
    /// <paramref name="partition"/>, the partition the call or the listing is in (its scope key before the first <c>:</c>, so
    /// every subscope's); null where it's not this source's to say.
    /// </summary>
    ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct);
}

/// <summary>
/// Whether a <see cref="FlagAttribute"/> is on for the operation's partition, as a <see cref="GatedAttribute"/> gate reads it:
/// the app's <see cref="IFlagSource"/> where it answers, else <c>Levee.Plans</c>. Read from an operation in a partition, its
/// handler or one of its admissions.
/// </summary>
public interface IFlags
{
    /// <summary>Whether <typeparamref name="TFlag"/> is on for the operation's partition.</summary>
    Task<bool> IsOnAsync<TFlag>(CancellationToken ct);
}

/// <summary><c>Levee.Plans</c>' answer, where the app composes it: the platform's setting for the partition, else its plan's.</summary>
internal interface IModuleFlags
{
    Task<bool> IsOnAsync(string flag, string partition, CancellationToken ct);
}

/// <summary>Every answer to whether a flag is on: the app's source first, then Levee.Plans', else off, the same for a gate, a listing and a handler.</summary>
internal sealed class Flags(IServiceProvider services, FlagDeclarations declared, CurrentOperation current) : IFlags
{
    public static readonly RunTimeCheck Unanswered = new("Plans",
        "IFlags was asked whether {0} is on, and nothing answers it: the app neither registers an IFlagSource nor composes Levee.Plans. "
        + "Fix: register the app's own flag service in Composition, services.AddSingleton<IFlagSource, <YourFlagSource>>(), "
        + "or reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include=\"Levee.Plans\" />).");

    public static readonly RunTimeCheck ReadOutsidePartition = new("Plans",
        "IFlags.IsOnAsync was called {0}, and it reads the operation's own partition. Fix: call it from an operation in a partition's scope (IScopedOperation), "
        + "its handler or one of its admissions.");

    public async Task<bool> IsOnAsync<TFlag>(CancellationToken ct)
    {
        var flag = declared.Name(typeof(TFlag));
        var context = current.Context ?? throw new InvalidOperationException(Flags.ReadOutsidePartition.Format("outside an operation"));
        var partition = context.Scope.Partition
            ?? throw new InvalidOperationException(Flags.ReadOutsidePartition.Format($"from {context.Descriptor.Name}, which runs in no partition"));
        return await IsOnAsync(flag, partition, context, ct);
    }

    /// <summary>Whether <paramref name="flag"/> is on for <paramref name="partition"/>, the source asked as a check of <paramref name="checkedFor"/> (none for a listing).</summary>
    public async Task<bool> IsOnAsync(string flag, string partition, OperationContext? checkedFor, CancellationToken ct)
    {
        var (sourced, answered) = await AskAsync(flag, partition, checkedFor, ct);
        if (answered is { } on)
        {
            return on;
        }
        return services.GetService<IModuleFlags>() is { } module ? await module.IsOnAsync(flag, partition, ct)
            : sourced ? false
            : throw new InvalidOperationException(Flags.Unanswered.Format(flag));
    }

    /// <summary>
    /// Whether the app registers a source, read from its registrations, never by making one: the container's, else the
    /// composition's. One that can say neither is read as having none, so a gate only a source would answer refuses the start.
    /// </summary>
    public static bool Sourced(IServiceProvider services) =>
        services.GetService<IServiceProviderIsService>() is { } registered ? registered.IsService(typeof(IFlagSource))
        : services.GetService<ComposedRegistrations>()?.Services.Any(d => d.ServiceType == typeof(IFlagSource) && !d.IsKeyedService) == true;

    /// <summary>The app's source, made and asked as a check of <paramref name="checkedFor"/>: it acts for no call.</summary>
    private async Task<(bool Sourced, bool? On)> AskAsync(string flag, string partition, OperationContext? checkedFor, CancellationToken ct)
    {
        AmbientOperation.CheckedFor = checkedFor;
        using (AmbientOperation.Check())
        {
            // One registered is made or fails: a factory answering no source never hands its flags to Levee.Plans.
            return Sourced(services) ? (true, await services.GetRequiredService<IFlagSource>().IsOnAsync(flag, partition, ct)) : (false, null);
        }
    }
}

/// <summary>An operation behind a flag, refused before its handler where the flag is off for its partition, and left out of that partition's listings.</summary>
internal sealed class FlagGate(Flags flags, FlagDeclarations declared) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (context.Descriptor.Get<GatedAttribute>() is not { } gated)
        {
            return null;
        }
        var flag = declared.Name(gated.Flag);
        // The start refuses a gate outside a partition; were one reached, it's off, never open.
        return context.Scope.Partition is { } partition && await flags.IsOnAsync(flag, partition, context, ct)
            ? null
            : Error.Forbidden(LeveeErrors.FlagOff, $"{context.Descriptor.Name} is behind the flag {flag}, which is off for this tenant.");
    }

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        // A listing in no partition can't say whose flag: each call there is still judged as it's sent.
        if (context.Scope.Partition is not { } partition || !operations.Any(o => o.Get<GatedAttribute>() is not null))
        {
            return operations;
        }
        var on = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var flag in operations.Select(o => o.Get<GatedAttribute>()).OfType<GatedAttribute>().Select(g => declared.Name(g.Flag)).Distinct(StringComparer.Ordinal))
        {
            on[flag] = await flags.IsOnAsync(flag, partition, checkedFor: null, ct);
        }
        return operations.Where(o => o.Get<GatedAttribute>() is not { } gated || on[declared.Name(gated.Flag)]);
    }
}

/// <summary>
/// The app's flags and the gates naming them, as the assemblies of its operations declare them (LEVEE240 holds each to a
/// project that declares an operation), with every problem in how they're declared: whatever answers them, a gate holds only
/// where they do.
/// </summary>
internal sealed partial class FlagDeclarations
{
    private readonly FrozenDictionary<Type, string> _flags;

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    internal static partial Regex Named();

    public FlagDeclarations(OperationCatalog catalog)
        : this(catalog.All, FlagDeclarations.Declared(catalog))
    {
    }

    internal FlagDeclarations(IReadOnlyList<OperationDescriptor> operations, IEnumerable<Type> declared)
    {
        var gated = operations.Where(o => o.Get<GatedAttribute>() is not null).ToList();
        // A flag named only by a gate or a plan, from an assembly with no operation, is found by being named.
        var types = declared
            .Concat(gated.Select(o => o.Get<GatedAttribute>()!.Flag))
            .Concat(declared.SelectMany(t => t.GetCustomAttribute<PlanAttribute>()?.Flags ?? []))
            .Distinct().ToList();
        var flags = types.Where(t => t.GetCustomAttribute<FlagAttribute>() is not null).Select(t => (Type: t, t.GetCustomAttribute<FlagAttribute>()!.Name)).ToList();
        List<string> problems = [];
        problems.AddRange(flags.Where(f => f.Name is null || !FlagDeclarations.Named().IsMatch(f.Name)).Select(f => PlanChecks.Unnamed.Format(f.Type.Name, "Flag", f.Name)));
        problems.AddRange(flags.GroupBy(f => f.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => PlanChecks.Twice.Format(string.Join(" and ", g.Select(f => f.Type.Name).Order(StringComparer.Ordinal)), "Flag", g.Key)));
        foreach (var operation in gated)
        {
            var flag = operation.Get<GatedAttribute>()!.Flag;
            if (flag.GetCustomAttribute<FlagAttribute>() is null)
            {
                problems.Add(PlanChecks.NoFlag.Format(operation.Name, $"[Gated(typeof({flag.Name}))]", flag.Name));
            }
            if (operation.Platform || operation.Unscoped || operation.Level == ScopeLevel.Parent)
            {
                problems.Add(PlanChecks.GatedOutside.Format(operation.Name, flag.Name,
                    operation.Platform ? "it's the platform's" : operation.Unscoped ? "it's unscoped" : "it runs at its parent's level"));
            }
        }
        Problems = problems;
        _flags = flags.Where(f => f.Name is not null).ToFrozenDictionary(f => f.Type, f => f.Name);
    }

    /// <summary>Every type the assemblies of <paramref name="catalog"/>'s operations declare: where a plan, a flag or a tenant's settings is.</summary>
    // A Contracts assembly that loads only in part throws here: a declaration it couldn't load is one nothing would hold.
    public static IEnumerable<Type> Declared(OperationCatalog catalog) => catalog.All.Select(o => o.InputType.Assembly).Distinct().SelectMany(a => a.GetTypes());

    /// <summary>Every problem in how they're declared, each with its fix; none where they hold.</summary>
    public IReadOnlyList<string> Problems { get; }

    public bool IsFlag(string name) => Held()._flags.Values.Contains(name, StringComparer.Ordinal);

    /// <summary>The name <paramref name="type"/> is declared by, as a <see cref="FlagAttribute"/>: LEVEE240 holds the type, this a test's or a reflection's.</summary>
    public string Name(Type type) => Held()._flags.GetValueOrDefault(type)
        ?? (type.GetCustomAttribute<FlagAttribute>() is { } flag ? flag.Name : throw new InvalidOperationException(PlanChecks.NotDeclared.Format(type.Name, "Flag", "<your.flag>")));

    private FlagDeclarations Held() => Problems.Count == 0 ? this : throw new InvalidOperationException(string.Join(Environment.NewLine, Problems));
}

/// <summary>Whether a gate has something to answer it, and a plan's limit the module that holds it, as a Host starts.</summary>
internal sealed class FlagsAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) => Task.FromResult(PlanChecks.Problems(services));
}
