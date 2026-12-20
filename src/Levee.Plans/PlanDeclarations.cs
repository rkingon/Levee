using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;

namespace Levee.Plans;

/// <summary>A declared plan: its name, the flags it turns on, and the quota limits it sets in place of the declared ones.</summary>
internal sealed record DeclaredPlan(Type Type, string Name, bool Default, FrozenSet<string> Flags, FrozenDictionary<string, int> Limits);

/// <summary>
/// The app's plans and tenant settings, and its flags as core declares them (<see cref="FlagDeclarations"/>), as the
/// assemblies of its operations declare them (LEVEE240 holds each to a project that declares an operation, so none is outside
/// them), with every problem in how they're declared: the Host's start says them all at once, and anything that reads them
/// throws them in a Host never started.
/// </summary>
internal sealed class PlanDeclarations
{
    private readonly FrozenDictionary<string, DeclaredPlan> _plans;
    private readonly FlagDeclarations _flags;
    private readonly FrozenDictionary<Type, string> _settings;
    private readonly string? _default;

    public PlanDeclarations(OperationCatalog catalog, FlagDeclarations flags)
        : this(catalog.All, [.. FlagDeclarations.Declared(catalog)], flags)
    {
    }

    internal PlanDeclarations(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<Type> declared)
        : this(operations, declared, new FlagDeclarations(operations, declared))
    {
    }

    private PlanDeclarations(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<Type> declared, FlagDeclarations flags)
    {
        _flags = flags;
        var types = declared.Distinct().ToList();
        List<string> problems = [.. _flags.Problems];

        var plans = types.Where(t => t.GetCustomAttribute<PlanAttribute>() is not null).Select(t => (Type: t, Plan: t.GetCustomAttribute<PlanAttribute>()!)).ToList();
        var settings = types.Where(t => t.GetCustomAttribute<TenantSettingsAttribute>() is not null)
            .Select(t => (Type: t, t.GetCustomAttribute<TenantSettingsAttribute>()!.Name)).ToList();

        foreach (var (kind, named) in new[]
                 {
                     ("Plan", plans.Select(p => (p.Type, p.Plan.Name))),
                     ("TenantSettings", settings.Select(s => (s.Type, s.Name))),
                 })
        {
            var list = named.ToList();
            problems.AddRange(list.Where(n => n.Name is null || !FlagDeclarations.Named().IsMatch(n.Name)).Select(n => PlanChecks.Unnamed.Format(n.Type.Name, kind, n.Name)));
            problems.AddRange(list.GroupBy(n => n.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => PlanChecks.Twice.Format(string.Join(" and ", g.Select(n => n.Type.Name).Order(StringComparer.Ordinal)), kind, g.Key)));
        }

        var defaults = plans.Where(p => p.Plan.Default).ToList();
        if (plans.Count > 0 && defaults.Count != 1)
        {
            problems.Add(PlansChecks.Defaults.Format(defaults.Count == 0 ? "none of them is" : $"{string.Join(", ", defaults.Select(d => d.Type.Name).Order(StringComparer.Ordinal))} each are"));
        }

        var quotas = operations.Where(o => o.Quota is not null).GroupBy(o => o.Quota!.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Quota!, StringComparer.Ordinal);
        foreach (var (type, plan) in plans)
        {
            foreach (var named in plan.Flags.Where(f => f.GetCustomAttribute<FlagAttribute>() is null))
            {
                problems.Add(PlanChecks.NoFlag.Format(type.Name, $"[Plan(Flags = [typeof({named.Name})])]", named.Name));
            }
            var limits = type.GetCustomAttributes<PlanLimitAttribute>().ToList();
            foreach (var twice in limits.GroupBy(l => l.Quota, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                problems.Add(PlansChecks.LimitUnfit.Format(type.Name, twice.Key, "it names it twice"));
            }
            foreach (var limit in limits)
            {
                string? why = limit switch
                {
                    { Limit: < 1 } => $"its limit is {limit.Limit}, and a quota allows at least one call",
                    _ when !quotas.TryGetValue(limit.Quota, out var quota) => "no operation declares that quota",
                    _ when quotas[limit.Quota].By != QuotaBy.Scope => $"it's counted By = QuotaBy.{quotas[limit.Quota].By}, which no one partition's plan decides",
                    _ => null,
                };
                if (why is not null)
                {
                    problems.Add(PlansChecks.LimitUnfit.Format(type.Name, limit.Quota, why));
                }
            }
        }

        foreach (var (type, _) in settings)
        {
            if (Unmade(type) is { } why)
            {
                problems.Add(PlansChecks.SettingsUnmade.Format(type.Name, why));
            }
        }

        Problems = problems;
        _plans = plans.Where(p => p.Plan.Name is not null).DistinctBy(p => p.Plan.Name, StringComparer.Ordinal).ToFrozenDictionary(p => p.Plan.Name, p => new DeclaredPlan(p.Type, p.Plan.Name, p.Plan.Default,
            p.Plan.Flags.Select(f => f.GetCustomAttribute<FlagAttribute>()?.Name).OfType<string>().ToFrozenSet(StringComparer.Ordinal),
            p.Type.GetCustomAttributes<PlanLimitAttribute>().DistinctBy(l => l.Quota, StringComparer.Ordinal).ToFrozenDictionary(l => l.Quota, l => l.Limit, StringComparer.Ordinal)),
            StringComparer.Ordinal);
        _settings = settings.Where(s => s.Name is not null).ToFrozenDictionary(s => s.Type, s => s.Name);
        _default = defaults.Count == 1 ? defaults[0].Plan.Name : null;
    }

    /// <summary>Every problem in how they're declared, each with its fix; none where they hold.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The plan a partition the platform set none for is on; null where no plan is declared.</summary>
    public DeclaredPlan? Default => Held()._default is { } name ? _plans[name] : null;

    public DeclaredPlan? Plan(string name) => Held()._plans.GetValueOrDefault(name);

    public bool IsFlag(string name) => Held()._flags.IsFlag(name);

    /// <summary>The name <paramref name="type"/> is declared by, as a <see cref="FlagAttribute"/>.</summary>
    public string Flag(Type type) => Held()._flags.Name(type);

    /// <summary>The name <paramref name="type"/> is kept under, as a <see cref="TenantSettingsAttribute"/>, checked as one where it's first asked.</summary>
    public string Settings(Type type)
    {
        if (Held()._settings.TryGetValue(type, out var name))
        {
            return name;
        }
        var declared = type.GetCustomAttribute<TenantSettingsAttribute>()
            ?? throw new InvalidOperationException(PlanChecks.NotDeclared.Format(type.Name, "TenantSettings", "<your.settings>"));
        return Unmade(type) is { } why ? throw new InvalidOperationException(PlansChecks.SettingsUnmade.Format(type.Name, why)) : declared.Name;
    }

    private PlanDeclarations Held() => Problems.Count == 0 ? this : throw new InvalidOperationException(string.Join(Environment.NewLine, Problems));

    /// <summary>Why <paramref name="type"/> can't be what a partition the platform set nothing for reads, or kept as it's set; null where it can.</summary>
    private static string? Unmade(Type type)
    {
        if (LeveeJson.FindSecret(type, LeveeJson.Options) is { } secret)
        {
            return $"it holds a secret ({secret}), which a row every subscope of the partition reads would show";
        }
        try
        {
            return JsonSerializer.Deserialize("{}", type, LeveeJson.Options) is null ? "it reads no value from no members" : null;
        }
        // Whatever the serializer throws for a type it can't make from nothing (a member with no default, no constructor it can call).
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            return "a member has no default, so a partition the platform set nothing for has nothing to read";
        }
    }
}

internal static class PlansChecks
{
    private const string Area = "Plans";

    public static readonly StartupCheck Defaults = new(Area,
        "The app declares plans, and {0} the Default, the plan of every partition the platform set none for. Fix: [Plan(\"<your.plan>\", Default = true)] on exactly one.");

    public static readonly StartupCheck LimitUnfit = new(Area,
        "The plan {0} limits the quota {1}, but {2}. Fix: [PlanLimit(\"<your.quota>\", <YourLimit>)] for a quota an operation declares "
        + "[Quota(\"<your.quota>\", By = QuotaBy.Scope, ...)], once per plan, at least 1.");

    public static readonly StartupCheck SettingsUnmade = new(Area,
        "{0} is a tenant's settings, but {1}. Fix: default every member, public sealed record {0}(<YourType> <YourMember> = <YourDefault>), "
        + "and keep a secret in a sealed credential, never a tenant's settings.");

    public static readonly RunTimeCheck OutsidePartition = new(Area,
        "IPlans.{0} was called {1}, and it reads the operation's own partition. Fix: call it from an operation in a partition's scope (IScopedOperation), "
        + "its handler or one of its admissions.");

    public static readonly RunTimeCheck OutsidePlatformWrite = new(Area,
        "IPlans.{0} was called {1}, and what the platform decides for a tenant is written by the platform alone. "
        + "Fix: call it from the handler of a platform write, [Operation(\"<your.operation>\", \"<your.access>\", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)].");

    public static readonly RunTimeCheck StoredPlanUndeclared = new(Area,
        "The partition {0} is on the plan {1}, which no [Plan] declares now, so what it allows is unknown. "
        + "Fix: put it on a declared plan from a platform write, IPlans.SetPlanAsync(\"{0}\", \"<your.plan>\", ct), or declare [Plan(\"{1}\")] again.");

    public static readonly RunTimeCheck SettingsUnread = new(Area,
        "The partition {0}'s {1} ({2}) as kept doesn't read as {2} now: {3}. Fix: set them again from a platform write, IPlans.SetSettingsAsync(\"{0}\", <YourSettings>, ct), "
        + "or keep {2} reading what it was written as.");

    public static readonly StartupCheck Unisolated = new(Area,
        "{0} isn't held as Levee.Plans installs it: {1}. Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner, which puts its isolation back.");
}
