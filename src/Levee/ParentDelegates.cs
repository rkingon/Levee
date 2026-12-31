namespace Levee;

/// <summary>
/// The parent a caller acts under by a member's consent there, and the client the member consented to: a parent's delegate's
/// own, or, for queued work, the job's (restored onto the copy its run acts as). Every partition such a caller reaches is
/// held, as each unit of work opens, to being under that parent then and to the member's membership of it then; at a parent's
/// level, only that parent.
/// </summary>
internal static class ParentBound
{
    internal sealed record Consented(string Parent, string? Client);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, Consented> Restored = [];

    /// <summary>Holds <paramref name="principal"/>, a restored run's copy, to <paramref name="parent"/>; nothing where it's blank.</summary>
    public static void Keep(Principal principal, string? parent, string? client)
    {
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Restored.AddOrUpdate(principal, new Consented(parent, string.IsNullOrWhiteSpace(client) ? null : client));
        }
    }

    /// <summary>The parent <paramref name="principal"/> is held to by a member's consent there; null for any other.</summary>
    public static string? Of(Principal principal) => Bound(principal)?.Parent;

    /// <summary>The client a restored run's work was queued through, where it was queued under a parent's consent.</summary>
    public static string? ClientOf(Principal principal) => Restored.TryGetValue(principal, out var kept) ? kept.Client : null;

    // A restored copy's kept parent first: what its job was queued under is what it's held to, whatever it was restored as.
    private static Consented? Bound(Principal principal) =>
        Restored.TryGetValue(principal, out var kept) ? kept
        : principal is IParentDelegatePrincipal { ParentKey: var own, Client: var client } ? new Consented(own, client)
        : null;
}

/// <summary>
/// Who Levee reads a parent's name as, for the consent page and Connected apps (Levee.Identity's <c>t.ParentNames</c>): held
/// to that one parent, it runs the app's declared naming read at that parent's level and nothing else, a read of the parent's
/// own rows, no partition's, no write. Made by Levee alone, for a parent the member reading the page belongs to, so the access
/// policy grants it by its type; recorded as the system acting.
/// </summary>
public sealed record ParentNamer : Principal, IParentScopedPrincipal
{
    internal ParentNamer(Type operation, string parent)
        : base(IdentitySender.Subject)
    {
        Operation = operation;
        Parent = parent;
    }

    /// <summary>The parent whose name is read.</summary>
    public string Parent { get; }

    /// <summary>The one operation it runs: the app's declared naming read.</summary>
    internal Type Operation { get; }

    public override SubjectKind Kind => SubjectKind.System;

    string IParentScopedPrincipal.ParentKey => Parent;

    /// <summary>Why it may not run <paramref name="descriptor"/> at <paramref name="at"/>: anything but its naming read, read-only, at its own parent's level.</summary>
    internal Error? Refuses(OperationDescriptor descriptor, WorkScope at) =>
        descriptor.InputType == Operation && descriptor.ReadOnly && at.Key is null && at.Parent == Parent ? null
            : Error.Forbidden(LeveeErrors.AccessNotGranted, $"{descriptor.Name} isn't the parent's naming read at {Parent}'s level, the one read sign-in sends to name a parent.");
}
