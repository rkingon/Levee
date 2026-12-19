using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A plan a partition is on (<c>free</c>, <c>pro</c>): the flags it turns on and, by <see cref="PlanLimitAttribute"/>, the
/// quota limits it allows. A public sealed record in Contracts, named by its argument (LEVEE240); one plan is the
/// <see cref="Default"/> every partition the platform set none for is on. Which plan a partition is on is the platform's to
/// set (<see cref="IPlans.SetPlanAsync"/>), kept by <c>Levee.Plans</c>.
/// </summary>
/// <param name="name">Lowercase and dotted (<c>pro</c>, <c>team.annual</c>): what the platform sets a partition's plan by, so never renamed.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("Plans a tenant is on (free, pro) and what each allows",
    Shape = "A [Plan(\"<your.plan>\", Flags = [typeof(<YourFlag>)])] public sealed record in Contracts per plan, one Default = true, [PlanLimit(...)] beside it; a platform write sets a partition's with IPlans.SetPlanAsync(partition, plan). Never a plan column of the app's, nor an if on a plan's name.",
    Index = "a `[Plan(name)]` record, set by `IPlans.SetPlanAsync`",
    Doc = "docs/plans.md#A tenant's plan")]
public sealed class PlanAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>The plan of every partition the platform set none for: exactly one, where any plan is declared.</summary>
    public bool Default { get; set; }

    /// <summary>The <see cref="FlagAttribute"/> records it turns on, by type; a partition's own setting of a flag comes first.</summary>
    public Type[] Flags { get; set; } = [];
}

/// <summary>
/// A quota's limit on a <see cref="PlanAttribute"/> record: in place of the <see cref="QuotaAttribute.Limit"/> it declares, up
/// or down, for each partition on the plan. Only for a quota counted <see cref="QuotaBy.Scope"/>, which a partition's plan
/// decides; each scope keeps its own count, as it does without one.
/// </summary>
/// <param name="quota">The quota, as its operations' <see cref="QuotaAttribute"/> names it.</param>
/// <param name="limit">How many calls a window allows on the plan, at least 1.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
[Brief("A quota's limit per plan (100 lookups an hour on free, 10,000 on pro)",
    Shape = "[PlanLimit(\"<your.quota>\", <YourLimit>)] on the [Plan] record, for a [Quota] counted By = QuotaBy.Scope; the [Quota]'s own Limit wherever no plan names one. Never a limit read in a handler or an admission.",
    Index = "`[PlanLimit(quota, limit)]` on a plan",
    Doc = "docs/plans.md#A quota's limit per plan")]
public sealed class PlanLimitAttribute(string quota, int limit) : Attribute
{
    public string Quota { get; } = quota;

    public int Limit { get; } = limit;
}

/// <summary>
/// A flag, on or off for each partition: as the app's own flag service answers it (<see cref="IFlagSource"/>), else on where
/// its plan turns it on (<see cref="PlanAttribute.Flags"/>) unless the platform set it otherwise for the partition
/// (<see cref="IPlans.SetFlagAsync"/>). A public sealed record in Contracts, named by its argument, referenced by its type
/// (LEVEE240): an operation behind it is <see cref="GatedAttribute"/>, a handler asks <see cref="IFlags.IsOnAsync{TFlag}"/>.
/// </summary>
/// <param name="name">Lowercase and dotted (<c>exports.csv</c>): what the platform sets it by, so never renamed.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("A feature on for some tenants (a plan's feature, a beta)",
    Shape = "A [Flag(\"<your.flag>\")] public sealed record in Contracts; [Gated(typeof(<YourFlag>))] on an operation behind it, refused flag.off and unlisted where it's off; await flags.IsOnAsync<YourFlag>(ct) (IFlags) in a handler that only varies. Never a flag read by its name, nor a setting of the deployment's.",
    Index = "a `[Flag(name)]` record, `[Gated(typeof(...))]` on an operation",
    Doc = "docs/plans.md#A flag")]
public sealed class FlagAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// An operation behind a <see cref="FlagAttribute"/>: where the flag is off for the partition it runs in, it's refused
/// <see cref="LeveeErrors.FlagOff"/> before its handler, and a listing at that partition leaves it out. Only on an operation
/// that runs in a partition's scope, in a Host where <c>Levee.Plans</c> or the app's <see cref="IFlagSource"/> answers it, which
/// refuses to start otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[OperationMetadata]
public sealed class GatedAttribute(Type flag) : Attribute
{
    public Type Flag { get; } = flag;
}

/// <summary>
/// Settings the platform decides for each partition (its seats, how long it keeps its history), kept per partition, read in
/// the operation's own transaction (<see cref="IPlans.SettingsAsync{TSettings}"/>) and set by a platform write
/// (<see cref="IPlans.SetSettingsAsync{TSettings}"/>). A public sealed record in Contracts, every member defaulted: what a
/// partition the platform set nothing for reads. Not a deployment's settings (<see cref="SettingsAttribute"/>), read from
/// configuration, nor what a tenant decides for itself, which is its own aggregate.
/// </summary>
/// <param name="name">Lowercase and dotted (<c>branding</c>): what they're kept under, so never renamed.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("Values the platform sets per tenant (its seats, how long it keeps history)",
    Shape = "A [TenantSettings(\"<your.settings>\")] public sealed record in Contracts, every member defaulted; await plans.SettingsAsync<YourSettings>(ct) in the partition's operation, plans.SetSettingsAsync(partition, value, ct) from a platform write. Never [Settings] (the deployment's), nor a table of the app's a tenant's write can change.",
    Index = "a `[TenantSettings(name)]` record, read with `IPlans.SettingsAsync`",
    Doc = "docs/plans.md#A tenant's settings")]
public sealed class TenantSettingsAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// What the platform decided for a partition (its plan, its flags, its settings), kept by <c>Levee.Plans</c>, which the app
/// composes by referencing it: read by the partition's operations in their own transaction, written by a platform write
/// alone, Postgres refusing any other. Each call holds to its place, throwing otherwise.
/// </summary>
[ProvidedByModule("Levee.Plans")]
public interface IPlans
{
    /// <summary>
    /// The operation's partition's plan, as its <see cref="PlanAttribute"/> names it: the one the platform set, else the
    /// <see cref="PlanAttribute.Default"/>; null where no plan is declared. From an operation in a partition.
    /// </summary>
    Task<string?> PlanAsync(CancellationToken ct);

    /// <summary>
    /// Whether <typeparamref name="TFlag"/> is on for the operation's partition, as <see cref="IFlags.IsOnAsync{TFlag}"/> answers
    /// it, which a handler asks. From an operation in a partition.
    /// </summary>
    Task<bool> IsOnAsync<TFlag>(CancellationToken ct);

    /// <summary>
    /// The operation's partition's <typeparamref name="TSettings"/>: as the platform set them, else the record's defaults. From an
    /// operation in a partition.
    /// </summary>
    Task<TSettings> SettingsAsync<TSettings>(CancellationToken ct);

    /// <summary>
    /// Puts <paramref name="partition"/> on <paramref name="plan"/> from a platform write's handler, committing with it; one no
    /// <see cref="PlanAttribute"/> declares is <see cref="LeveeErrors.InvalidInput"/>. Set after the partition is founded: a
    /// founding write takes a partition with none of the platform's rows.
    /// </summary>
    Task<Result<Unit>> SetPlanAsync(string partition, string plan, CancellationToken ct);

    /// <summary>
    /// Turns <paramref name="flag"/> on or off for <paramref name="partition"/> whatever its plan says, or back to its plan's
    /// with null: from a platform write's handler. One no <see cref="FlagAttribute"/> declares is <see cref="LeveeErrors.InvalidInput"/>.
    /// Where the app's <see cref="IFlagSource"/> answers the flag, its answer stands: this holds where it answers null.
    /// </summary>
    Task<Result<Unit>> SetFlagAsync(string partition, string flag, bool? on, CancellationToken ct);

    /// <summary>Sets <paramref name="partition"/>'s <typeparamref name="TSettings"/> from a platform write's handler, committing with it.</summary>
    Task SetSettingsAsync<TSettings>(string partition, TSettings settings, CancellationToken ct);
}

/// <summary>
/// What core holds of plans and flags: a gate needs something to answer it (the app's <see cref="IFlagSource"/> or
/// Levee.Plans), a plan's limit needs Levee.Plans, and how a flag is declared holds whichever answers it.
/// </summary>
internal static class PlanChecks
{
    private const string Area = "Plans";

    public static readonly StartupCheck Uncomposed = new(Area,
        "{0} declares {1}, and the app doesn't compose Levee.Plans, which keeps it: {2}. "
        + "Fix: reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include=\"Levee.Plans\" />).");

    public static readonly StartupCheck Unanswered = new(Area,
        "{0} declares [Gated(typeof({1}))], and the app doesn't compose Levee.Plans nor register an IFlagSource, either of which answers its flag: "
        + "it would run for every tenant, whatever its flag. Fix: reference Levee.Plans from the Adapter project that declares the app's context "
        + "(<PackageReference Include=\"Levee.Plans\" />), or register the app's own flag service in Composition, services.AddScoped<IFlagSource, <YourFlagSource>>().");

    public static readonly StartupCheck Unnamed = new(Area,
        "{0}'s [{1}(\"{2}\")] isn't lowercase and dotted, and it's what the platform sets it by. Fix: [{1}(\"<your.name>\")], named once and never renamed.");

    public static readonly StartupCheck Twice = new(Area,
        "{0} are each [{1}(\"{2}\")], and a name is what one of them is kept by. Fix: give each a name of its own.");

    public static readonly StartupCheck NoFlag = new(Area,
        "{0}'s {1} names {2}, which isn't a [Flag] record, so nothing turns it on. Fix: [Flag(\"<your.flag>\")] public sealed record {2}; in Contracts.");

    public static readonly StartupCheck GatedOutside = new(Area,
        "{0} is [Gated(typeof({1}))], but {2}, and a flag is on or off for a partition. Fix: gate an operation that runs in a partition's scope "
        + "(IScopedOperation), or take [Gated] off and decide it in the platform's own policy.");

    public static readonly RunTimeCheck NotDeclared = new(Area,
        "{0} isn't a [{1}] record, so IPlans has nothing to read it by. Fix: [{1}(\"{2}\")] public sealed record {0}; in Contracts (LEVEE240).");

    /// <summary>As <see cref="Problems(OperationCatalog, bool, bool)"/>, for the process <paramref name="services"/> is: never making its source.</summary>
    public static IReadOnlyList<string> Problems(IServiceProvider services) =>
        PlanChecks.Problems(services.GetRequiredService<OperationCatalog>(), services.GetService<ComposedModules>()?.Provides<IPlans>() == true, Flags.Sourced(services));

    /// <summary>
    /// Each operation behind a flag nothing answers, and each plan limiting a quota where the app doesn't compose Levee.Plans:
    /// neither would be held, the operation running for every tenant and the quota at its declared limit. Where the app's
    /// source answers flags without Levee.Plans, how they're declared too, which Levee.Plans' own check says otherwise.
    /// </summary>
    public static IReadOnlyList<string> Problems(OperationCatalog catalog, bool composed, bool sourced)
    {
        if (composed)
        {
            return [];
        }
        var gated = sourced ? []
            : catalog.All.Where(o => o.Get<GatedAttribute>() is not null).Select(o => PlanChecks.Unanswered.Format(o.Name, o.Get<GatedAttribute>()!.Flag.Name));
        var declared = FlagDeclarations.Declared(catalog).ToList();
        var limited = declared.Where(t => Attribute.IsDefined(t, typeof(PlanAttribute)) && Attribute.IsDefined(t, typeof(PlanLimitAttribute)))
            .Select(t => PlanChecks.Uncomposed.Format(t.Name, "[PlanLimit(...)]", "its quotas would be held to their declared limits on every plan"));
        var flags = sourced ? new FlagDeclarations(catalog.All, declared).Problems : [];
        return [.. gated.Concat(limited).Concat(flags)];
    }
}

/// <summary>Stands in for <see cref="IPlans"/> where the app doesn't compose Levee.Plans: every call says so, with the fix.</summary>
internal sealed class UncomposedPlans : IPlans
{
    public static readonly RunTimeCheck NotComposed = new("Plans",
        "IPlans was asked {0}, and the app doesn't compose Levee.Plans, which keeps a tenant's plan, flags and settings. "
        + "Fix: reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include=\"Levee.Plans\" />).");

    private static InvalidOperationException Refused(string what) => new(UncomposedPlans.NotComposed.Format(what));

    public Task<string?> PlanAsync(CancellationToken ct) => throw Refused("for a partition's plan");

    public Task<bool> IsOnAsync<TFlag>(CancellationToken ct) => throw Refused($"whether {typeof(TFlag).Name} is on");

    public Task<TSettings> SettingsAsync<TSettings>(CancellationToken ct) => throw Refused($"for {typeof(TSettings).Name}");

    public Task<Result<Unit>> SetPlanAsync(string partition, string plan, CancellationToken ct) => throw Refused("to set a partition's plan");

    public Task<Result<Unit>> SetFlagAsync(string partition, string flag, bool? on, CancellationToken ct) => throw Refused("to set a partition's flag");

    public Task SetSettingsAsync<TSettings>(string partition, TSettings settings, CancellationToken ct) => throw Refused($"to set {typeof(TSettings).Name}");
}
