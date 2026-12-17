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
        StaffSignedIn => true,
        // A client staff connected is staff, held to the words they selected, only while bound to the connection its token carried.
        IStaffDelegatePrincipal => principal.GetType().GetCustomAttribute<SignedInAttribute>() is { Caller: Caller.StaffDelegate }
            && StaffDelegation.Of(principal) is not null,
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
            .Select(t => StaffOnlyChecks.OpenedUnknown.Format(t.Name));
}

/// <summary>
/// The platform's staff member signed in on the identity provider's own pages, sending what those pages send for them (taking a
/// credential they asked for): made by Levee.Identity's Host side alone, for someone signed in there within a fresh sign-in's
/// minutes under a live staff grant. Never a token's: no client acts as it.
/// </summary>
internal sealed record StaffSignedIn(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;

    public override CredentialKind? Credential => CredentialKind.Session;
}

internal static class StaffOnlyChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck OpenedUnknown = new(Area,
        "o.BeyondStaff<{0}>() opens {0} to callers who aren't staff, and the app composes no module of Levee's own contributing it, so it opens nothing: "
        + "an operation of the app's own is its access policy's already. Fix: name an operation a module the app composes contributes, or take the call out.");
}

/// <summary>
/// A module's own sender (an invitation's, a webhook's): the platform acting as the module, by its system principal or a job
/// that principal enqueued, never a person or a credential that shares its subject.
/// </summary>
internal static class ModuleSenders
{
    /// <summary>The sender's name where <paramref name="principal"/> is one a module declared, or null.</summary>
    public static string? Of(Principal principal, LeveeOptions options) =>
        principal is SystemPrincipal or JobPrincipal { System: true, Member: false, Guest: false } && options.ModuleSenders.Contains(principal.Subject)
            ? principal.Subject
            : null;

    /// <summary>Whether the module declared <paramref name="operation"/> as one <paramref name="sender"/> runs.</summary>
    public static bool Runs(string sender, OperationDescriptor operation, LeveeOptions options) =>
        options.ModuleSends.Any(s => s.Sender == sender && s.Operation == operation.InputType);

    public static Error Refusal(string sender, OperationDescriptor operation) =>
        Error.Forbidden(LeveeErrors.AccessNotGranted, $"{operation.Name} isn't an operation the module sending as {sender} declares it runs.");
}
