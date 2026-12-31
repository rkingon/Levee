using System.Collections.Frozen;

namespace Levee;

/// <summary>
/// What a principal's credential limits it to: its record's access (LEVEE044 holds it to what the token or key carried), or a
/// job's kept from its enqueuer; null when nothing limits it.
/// </summary>
internal static class CredentialLimits
{
    // A job's or a process's run, kept from whoever enqueued it, on the copy it runs as: whatever the app restores it as, it's
    // held to the words and the scope key its enqueuer's credential was.
    private sealed record Held(IReadOnlySet<string> Access, string? Scope);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, Held> Kept = [];

    public static void Keep(Principal principal, IReadOnlySet<string>? access, string? scope)
    {
        if (access is not null)
        {
            Kept.AddOrUpdate(principal, new Held(access.ToFrozenSet(StringComparer.Ordinal), string.IsNullOrWhiteSpace(scope) ? null : scope));
        }
    }

    public static IReadOnlySet<string>? Of(Principal principal)
    {
        IReadOnlySet<string>? limit = principal is IAccessLimitedPrincipal limited ? limited.Access : null;
        if (principal is JobPrincipal { Access: { } carried })
        {
            limit = Intersect(limit, carried);
        }
        return Kept.TryGetValue(principal, out var kept) ? Intersect(limit, kept.Access) : limit;
    }

    /// <summary>The scope keys a limited principal's credential is bound to: its own, and a restored job's kept one.</summary>
    public static IEnumerable<string> BoundTo(Principal principal)
    {
        if (Of(principal) is null)
        {
            yield break;
        }
        if ((principal as IScopedPrincipal)?.ScopeKey is { Length: > 0 } own)
        {
            yield return own;
        }
        if (Kept.TryGetValue(principal, out var kept) && kept.Scope is { Length: > 0 } restored)
        {
            yield return restored;
        }
    }

    /// <summary>
    /// What a caller holds, which what it grants (a key, an invitation, a role) can't exceed: what a member's roles here grant
    /// together, a credential's own access, both where both are known; null where Levee knows no limit, and the policy's grant
    /// of the write is the authority.
    /// </summary>
    public static IReadOnlySet<string>? HeldBy(OperationContext context, OperationCatalog catalog, LeveeOptions options) =>
        Here(context.Principal, context.Held, catalog.Words);

    /// <summary>
    /// The words <paramref name="principal"/> may use here (<see cref="OperationContext.Access"/>, and the ceiling of what it
    /// grants): a member's roles' words, held to <paramref name="declared"/> where it's known, and its credential's limit.
    /// </summary>
    public static IReadOnlySet<string>? Here(Principal principal, HeldRoles? held, IReadOnlySet<string>? declared)
    {
        var limit = Of(principal);
        if (principal is not IMemberPrincipal)
        {
            return limit;
        }
        var roles = held?.Access ?? FrozenSet<string>.Empty;
        return Intersect(limit, declared is null ? roles : roles.Where(declared.Contains).ToFrozenSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// The first word a role of <paramref name="roles"/> grants that the caller doesn't hold, and that role: what a membership
    /// or an invitation holding them would hand out beyond it. Null where it holds every one, or Levee knows no limit.
    /// </summary>
    private static (string Word, ResolvedRole Role)? Beyond(OperationContext context, OperationCatalog catalog, LeveeOptions options, IEnumerable<ResolvedRole> roles)
    {
        if (HeldBy(context, catalog, options) is not { } held)
        {
            return null;
        }
        foreach (var role in roles)
        {
            if (role.Access.Order(StringComparer.Ordinal).FirstOrDefault(w => !held.Contains(w)) is { } word)
            {
                return (word, role);
            }
        }
        return null;
    }

    /// <summary>
    /// Why the caller may not hand out <paramref name="roles"/> (<paramref name="verb"/> them, a membership or an invitation that
    /// <paramref name="reaches"/>): a credential bound to one scope key, which no membership's reach fits, or a word it doesn't
    /// hold. Null where it may.
    /// </summary>
    public static Error? Assigning(OperationContext context, OperationCatalog catalog, LeveeOptions options, IEnumerable<ResolvedRole> roles, string reaches, string verb) =>
        BoundTo(context.Principal).Any()
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller's credential is bound to one scope key, and {reaches}.")
            : Beyond(context, catalog, options, roles) is { } beyond
                ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond.Word}', so it can't {verb} {beyond.Role.Name}, which grants it.")
                : null;

    /// <summary>
    /// The access words a credential (a key, a client, <paramref name="what"/>) is issued, distinct and in one order: refused when
    /// one is blank or no operation declares it (<see cref="LeveeErrors.AccessUnknown"/>), it's Levee's own administration's
    /// (<see cref="LeveeErrors.AccessReserved"/>), or its issuer doesn't hold it (<see cref="LeveeErrors.AccessBeyondIssuer"/>).
    /// </summary>
    public static Result<string[]> Issuable(IReadOnlyCollection<string> access, OperationContext context, OperationCatalog catalog, LeveeOptions options, string what)
    {
        // A wire's array can carry a null its type says it can't.
        if (access.Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(LeveeErrors.AccessUnknown, "An access word is blank.");
        }
        var words = access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        // Before whether an operation declares it: Levee's own are declared wherever its administration is composed, and refused alike where it isn't.
        if (words.FirstOrDefault(ReservedAccess.Is) is { } reserved)
        {
            return Error.Forbidden(LeveeErrors.AccessReserved, $"'{reserved}' is the access of Levee's own administration, which no key or client is issued.");
        }
        var declared = catalog.All.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        var unknown = words.FirstOrDefault(w => !declared.Contains(w));
        if (words.Length == 0 || unknown is not null)
        {
            return Error.Validation(LeveeErrors.AccessUnknown, unknown is null ? $"{what} is issued for at least one access word." : $"No operation declares the access '{unknown}'.");
        }
        return HeldBy(context, catalog, options) is { } held && words.FirstOrDefault(w => !held.Contains(w)) is { } beyond
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't issue {what.ToLowerInvariant()} that does.")
            : words;
    }

    /// <summary>What a job or a process keeps of its caller's limit, in one order; null when nothing limits it.</summary>
    public static string[]? Stored(Principal principal) => Of(principal) is { } limit ? [.. limit.Order(StringComparer.Ordinal)] : null;

    public static IReadOnlySet<string>? Read(string[]? stored) => stored?.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> Intersect(IReadOnlySet<string>? limit, IReadOnlySet<string> other) =>
        limit is null ? other.ToFrozenSet(StringComparer.Ordinal) : limit.Where(other.Contains).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Why a principal its credential limits may not run <paramref name="descriptor"/> in <paramref name="scope"/>; null when it
    /// may, or when nothing limits it.
    /// </summary>
    public static Error? Refuses(OperationDescriptor descriptor, Principal principal, WorkScope scope)
    {
        if (Of(principal) is not { } limit)
        {
            return null;
        }
        if (!limit.Contains(descriptor.Access))
        {
            return Error.Forbidden(LeveeErrors.AccessNotGranted, $"The caller's credential wasn't issued '{descriptor.Access}'.");
        }
        // A member a credential limits acts in the one partition it consented to, never joining another.
        return principal is IMemberPrincipal && descriptor.Joins != Join.None
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name} runs outside the scope the member consented to.")
            : RefusesScope(descriptor.Name, principal, scope);
    }

    /// <summary>
    /// Why a principal its credential limits may not act in <paramref name="scope"/> at all, whatever it runs
    /// (<paramref name="what"/>); null when it may, or when nothing limits it.
    /// </summary>
    public static Error? RefusesScope(string what, Principal principal, WorkScope scope)
    {
        if (Of(principal) is null)
        {
            return null;
        }
        // A member a credential limits (a delegate, or work restored from one) acts in the one partition the member consented
        // to: never across their others (an unscoped read of their memberships).
        if (principal is IMemberPrincipal && scope.Unscoped)
        {
            return Error.Forbidden(LeveeErrors.ScopeViolation, $"{what} runs outside the scope the member consented to.");
        }
        // One consented at a parent reaches its partitions, each held by the database to being under it, and its own level alone.
        if (ParentBound.Of(principal) is { } parent && (scope.Platform || scope.Parent is { } at && at != parent))
        {
            return Error.Forbidden(LeveeErrors.ParentElsewhere, $"{what} runs {(scope.Platform ? "across every scope" : "at another parent's level")}, and its caller acts under a member's consent at {parent}.");
        }
        // A scope's credential is that scope key's, whole: another key, another mode, a parent's level and every scope are refused.
        return !scope.Unscoped && BoundTo(principal).Any(key => scope.Key != key)
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{what} runs outside the scope the caller's credential is bound to.")
            : null;
    }
}

/// <summary>
/// A role an assignment names, its name, and what it grants as it's assigned: a declared one's words, a tenant one's as its
/// row holds them now, those still assignable.
/// </summary>
internal sealed record ResolvedRole(MembershipRole Role, string Name, IReadOnlySet<string> Access);
