using System.Reflection;

namespace Levee;

/// <summary>
/// Who is the platform's staff, for an operation a module of Levee's own contributes (<see cref="OperationDescriptor.StaffOnly"/>):
/// by the record the Host's sign-in mapping makes for staff, never by what a principal says of itself
/// (<see cref="Principal.Kind"/>), and never the platform's machines (the system, its jobs, its client), which reach one only
/// where the app opens it and its policy grants it.
/// </summary>
internal static class StaffCallers
{
    public static bool Are(Principal principal) => principal switch
    {
        IMemberPrincipal or IScopedPrincipal or IParentScopedPrincipal or SystemPrincipal or JobPrincipal or AnonymousPrincipal => false,
        _ => principal.GetType().GetCustomAttribute<SignedInAttribute>() is { Caller: Caller.Staff },
    };

    /// <summary>
    /// Whether <paramref name="principal"/> passes the gate of <paramref name="operation"/>: staff for a staff-only operation,
    /// anyone for one the app opened or for the app's own.
    /// </summary>
    public static bool Pass(OperationDescriptor operation, Principal principal, LeveeOptions options) =>
        !operation.StaffOnly || Are(principal) || options.BeyondStaffOperations.Contains(operation.InputType);

    /// <summary>What a caller who isn't staff is refused with, for a staff-only operation the app didn't open.</summary>
    public static Error Refusal(OperationDescriptor operation) =>
        Error.Forbidden(LeveeErrors.StaffOnly, $"{operation.Name} is the platform's staff's alone, and the caller isn't staff.");

    /// <summary>Each type the app opened beyond staff that isn't a staff-only operation of its catalog, with the start's refusal.</summary>
    public static IEnumerable<string> Problems(OperationCatalog catalog, LeveeOptions options) =>
        options.BeyondStaffOperations.Where(t => catalog.Find(t) is not { StaffOnly: true })
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => StaffChecks.OpenedUnknown.Format(t.Name));
}

internal static class StaffChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck OpenedUnknown = new(Area,
        "o.BeyondStaff<{0}>() opens {0} to callers who aren't staff, and the app composes no module of Levee's own contributing it, so it opens nothing: "
        + "an operation of the app's own is its access policy's already. Fix: name an operation a module the app composes contributes, or take the call out.");
}

/// <summary>
/// What a module's operation in the catalog is held to as the dispatcher is first resolved: its module composed (a test's own
/// catalog parts included), and the handler the container resolves for it the module's own, registered as its package declares
/// it handles it, whatever the Host registered after composing.
/// </summary>
internal static class ModuleOperations
{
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
            // The one the container resolves: the last registered.
            var registered = registrations?.Services.LastOrDefault(d => d.ServiceType == handler);
            if (registered?.ImplementationType?.Assembly != assembly
                || !assembly.GetCustomAttributes<LeveeHandlesAttribute>().Any(h => h.Operation == operation.InputType))
            {
                yield return ModuleOperationChecks.Unhandled.Format(operation.Name, assembly.GetName().Name);
            }
        }
    }
}

/// <summary>The services the composition registered into, read once the container is built: every registration, the Host's after it included.</summary>
internal sealed class ComposedRegistrations(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
{
    public Microsoft.Extensions.DependencyInjection.IServiceCollection Services { get; } = services;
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
