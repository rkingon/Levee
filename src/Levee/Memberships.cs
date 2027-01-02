using System.Collections.Frozen;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// Who belongs to the operation's partition, or at a parent's level to its parent, with which roles: Levee's tables, read by
/// the dispatcher and by row-level security, so a partition's operation admits only its members, its parent's included, with
/// no admission of the app's. Changed in the operation's own transaction, so a membership commits or rolls back with the write
/// that grants it.
/// </summary>
[Brief("Who may do what",
    Shape = "IMemberships in the partition's write: GrantAsync(subject, [\"<YourRole>\", ...]) (the member's whole set of roles), RevokeAsync(subject) (scope.last_owner), at an organization too (Level = ScopeLevel.Parent); MineAsync() in an unscoped read; a platform write names an organization: FoundParentAsync(parent, subject), GrantAsync(parent, subject, roles); a platform read lists them, ParentsAsync(after, limit); a platform write ends one, EndParentAsync(parent), retiring the app's rows of it in the same write (scope.parent_held); the partition's own write declaring EndsPartition = true ends it, EndAsync(), its tables' rows removed or kept as its migrations declare (scope.partition_held, then scope.ended).",
    Index = "`IMemberships` in the partition's write",
    Doc = "docs/security.md#A subject in many scopes")]
public interface IMemberships
{
    /// <summary>
    /// The partition's own members, each with their roles, from any operation in a partition (its parent's members aren't
    /// listed: they're the parent's); at a parent's level, the parent's, from a member's operation there.
    /// </summary>
    Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> a member of the operation's partition holding <paramref name="roles"/>, or replaces the
    /// roles they hold with them, the whole set (duplicates collapsed; none refused: revoking is how a member holds none): from
    /// a partition's write, or at a parent's level from a member's write there, of the parent. Leaving no holder of the top
    /// role fails the operation with <see cref="LeveeErrors.LastOwner"/>: in a partition, none of its own and none through
    /// its parent.
    /// </summary>
    Task GrantAsync(string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="subject"/> from the operation's partition, or at a parent's level from the parent: from a write
    /// there. False when they weren't a member; removing the last holder of the top role fails the operation with
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task<bool> RevokeAsync(string subject, CancellationToken ct);

    /// <summary>
    /// The calling member's own partitions and parents, each with their roles and its <see cref="Membership.Level"/>: from an
    /// unscoped read a member (<see cref="IMemberPrincipal"/>) sends, before it's in any partition (a workspace switcher).
    /// Never another subject's; a partition reached through a parent is the parent's, listed once.
    /// </summary>
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> the first member of <paramref name="parent"/> (an organization), as the top role: from
    /// the platform's write that makes the parent's row (<c>Platform = true</c>), so its first owner commits with it. A parent
    /// with a member already fails the operation with <see cref="LeveeErrors.Taken"/>; a caller whose credential doesn't hold
    /// every word the top role grants, or is bound to a scope key, fails it with <see cref="LeveeErrors.AccessBeyondIssuer"/>, as
    /// a grant of that role does.
    /// </summary>
    Task FoundParentAsync(string parent, string subject, CancellationToken ct);

    /// <summary>
    /// <paramref name="parent"/>'s members, each with their roles: from a platform operation (<c>Platform = true</c>), read or
    /// write, whoever the access policy lets send it (staff, the platform's client, the system).
    /// </summary>
    Task<IReadOnlyList<PartitionMember>> ListAsync(string parent, CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="parent"/> holding <paramref name="roles"/>, or replaces the
    /// roles they hold with them, the whole set, as <see cref="GrantAsync(string, IReadOnlyCollection{MembershipRole}, CancellationToken)"/>
    /// does: from a platform write, never one sent from inside another operation. Leaving the parent with no holder of the top
    /// role, its last one's taken away included, fails the operation with <see cref="LeveeErrors.LastOwner"/>; a parent with none
    /// may be granted its top role. Refused with <see cref="LeveeErrors.AccessBeyondIssuer"/> for a role granting what the
    /// caller's credential doesn't hold.
    /// </summary>
    Task<Result<Unit>> GrantAsync(string parent, string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="subject"/> from <paramref name="parent"/>: from a platform write, never one sent from inside another
    /// operation. False when they weren't a member; removing the last holder of the top role fails the operation with
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task<bool> RevokeAsync(string parent, string subject, CancellationToken ct);

    /// <summary>
    /// The membership directory: every parent with a member, a partition under it, or (Levee.Invitations composed) a pending,
    /// unexpired invitation, in the order of their keys past <paramref name="after"/> (none: from the first), at most
    /// <paramref name="limit"/> (1 to <see cref="ParentsPage.Most"/>) of them: from a platform operation (<c>Platform = true</c>),
    /// never kept. Levee's own alone: a parent with only a registered client, or an organization only the app's tables hold, isn't
    /// one, and what the app keeps of an organization (its name, its plan) is the app's to read beside it.
    /// </summary>
    Task<ParentsPage> ParentsAsync(string? after, int limit, CancellationToken ct) =>
        throw new NotSupportedException(MembershipChecks.Unimplemented.Format(GetType().Name, nameof(ParentsAsync)));

    /// <summary>
    /// Ends <paramref name="parent"/>, an organization wound down: every member removed, the top role's last holder included,
    /// every client registered at it revoked and (Levee.Invitations installed) every pending invitation to it revoked, at once,
    /// from a platform write (<c>Platform = true</c>), never one sent from inside another operation. The app retires its own
    /// rows of it in the same write, so both commit or neither does. Refused with <see cref="LeveeErrors.ParentHeld"/>,
    /// changing nothing, while a partition under it would be left with no holder of the top role (its only ones the
    /// parent's), or a credential receipt for a client at it is still open. It ends what's there once: a later founding,
    /// owner's grant, invitation or client makes the parent again.
    /// </summary>
    Task<Result<Unit>> EndParentAsync(string parent, CancellationToken ct) =>
        throw new NotSupportedException(MembershipChecks.Unimplemented.Format(GetType().Name, nameof(EndParentAsync)));

    /// <summary>
    /// Ends the operation's partition, a tenant closed (an account of one person's own): every member removed, the top role's last
    /// holder included, with Levee's other rows of it in every scope of it (its tenant roles, its route claims, its connections'
    /// grants, and each installed module's), from the partition's own write declaring it (<c>EndsPartition = true</c>), at its
    /// key alone, by a caller bound to no subscope and holding no holder, never one sent from inside another operation. The app's
    /// rows of it, in every table held to a scope, go in the same write: removed by its handler, or kept or removed as its
    /// migrations declare (<c>KeepAfterEnding</c>, <c>RemoveAtEnding</c>); one left undeclared fails the write. Refused with
    /// <see cref="LeveeErrors.PartitionHeld"/>, changing nothing, while the partition is under a parent. From its commit nothing in
    /// it is read or written (<see cref="LeveeErrors.PartitionEnded"/>), and its key never comes back.
    /// </summary>
    Task<Result<Unit>> EndAsync(CancellationToken ct) =>
        throw new NotSupportedException(MembershipChecks.Unimplemented.Format(GetType().Name, nameof(EndAsync)));
}

/// <summary>A parent in the membership directory (<see cref="IMemberships.ParentsAsync"/>), as Levee holds it.</summary>
/// <param name="Parent">Its key, as the declared parent column spells it.</param>
/// <param name="Members">How many members it has.</param>
/// <param name="Owners">Some of the holders of the top role, the first by subject, at most 10: a sample, never the whole list.</param>
/// <param name="Partitions">How many partitions are under it.</param>
public sealed record ParentListing(string Parent, int Members, IReadOnlyList<string> Owners, int Partitions)
{
    /// <summary>Its pending invitations, unexpired; null where Levee.Invitations isn't composed.</summary>
    public int? PendingInvitations { get; init; }
}

/// <summary>A page of the membership directory, and the key to list past for the next; null for the last.</summary>
public sealed record ParentsPage(IReadOnlyList<ParentListing> Parents, string? Next)
{
    /// <summary>The most parents a page lists.</summary>
    public const int Most = 100;
}

/// <summary>A member of a partition, or of a parent, and the roles they hold there.</summary>
public sealed record PartitionMember(string Subject, IReadOnlySet<MembershipRole> Roles);

/// <summary>
/// A partition the caller is a member of, and the roles they hold there; or at <see cref="ScopeLevel.Parent"/> a parent,
/// <c>Partition</c> its key.
/// </summary>
public sealed record Membership(string Partition, IReadOnlySet<MembershipRole> Roles)
{
    /// <summary>Whether it's a partition's membership or a parent's, which reaches every partition under it.</summary>
    public ScopeLevel Level { get; init; }
}

/// <summary>
/// The roles a partition's members hold, each with the access words it grants, declared once
/// (<see cref="LeveeOptions.Membership"/>). The first declared is the top role: no change leaves a partition without a holder.
/// </summary>
[Brief("The platform administering an organization's people, its first owner included",
    Shape = "A Platform = true write naming the organization: IInvitations.InviteAsync(organization, address, roles, expiresAt), IMemberships.GrantAsync(organization, subject, roles); o.Invitations(i => i.DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(\", \", invite.RoleNames), invite.Expires, invite.InvitedBy))) delivers it, beside a partition's Deliver. A back-office client holds every word the top role grants (access.beyond_issuer).",
    Index = "`IInvitations.InviteAsync(organization, ...)`, `IMemberships.GrantAsync(organization, ...)` in a platform write; `DeliverToParents`; a back office registered for the top role's words",
    Doc = "docs/security.md#The platform administers an organization")]
public sealed class MembershipRoles
{
    private readonly List<(string Role, HashSet<string> Grants)> _roles = [];
    private readonly HashSet<string> _assignable = new(StringComparer.Ordinal);

    /// <summary>Declares <paramref name="role"/>, granting each of <paramref name="access"/> (operations' access words).</summary>
    public MembershipRoles Role(string role, params string[] access)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(access);
        if (_roles.Any(r => r.Role == role))
        {
            throw new ArgumentException($"The role '{role}' is declared twice: a role is declared once, with every access it grants.", nameof(role));
        }
        if (access.Length == 0 || access.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"The role '{role}' grants no access: name each operation's access word it grants.", nameof(access));
        }
        _roles.Add((role, new HashSet<string>(access, StringComparer.Ordinal)));
        return this;
    }

    /// <summary>
    /// Lets a role a tenant defines (<see cref="ITenantRoles"/>) grant each of <paramref name="access"/>, operations' access words:
    /// a tenant's role grants none but these, and one taken off stops granting through every role at once.
    /// </summary>
    public MembershipRoles Assignable(params string[] access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.Length == 0 || access.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Assignable names each access word a tenant's role may grant, none blank.", nameof(access));
        }
        if (access.FirstOrDefault(ReservedAccess.Is) is { } reserved)
        {
            throw new ArgumentException($"'{reserved}' is the access of Levee's own administration, which no tenant's role grants.", nameof(access));
        }
        _assignable.UnionWith(access);
        return this;
    }

    /// <summary>The access words a tenant's role may grant (<see cref="Assignable"/>).</summary>
    internal IReadOnlySet<string> AssignableAccess => _assignable;

    /// <summary>The access words <paramref name="role"/> grants.</summary>
    internal IReadOnlySet<string> GrantsOf(string role) => _roles.FirstOrDefault(r => r.Role == role).Grants ?? [];

    /// <summary>The words a tenant's role holding <paramref name="stored"/> grants: those still assignable.</summary>
    internal IReadOnlySet<string> TenantGrants(IEnumerable<string> stored) => stored.Where(_assignable.Contains).ToHashSet(StringComparer.Ordinal);

    /// <summary>The top role, which no change leaves a partition without; null when none is declared.</summary>
    internal string? Top => _roles.Count > 0 ? _roles[0].Role : null;

    internal IEnumerable<string> Names => _roles.Select(r => r.Role);

    internal bool Declares(string role) => _roles.Any(r => r.Role == role);

    /// <summary>The first of <paramref name="roles"/> no declaration names, in their order; null when each is declared.</summary>
    internal string? Undeclared(RoleSet roles) => roles.OfType<DeclaredRole>().Select(r => r.Name).FirstOrDefault(n => !Declares(n));

    /// <summary>Roles as the store keeps them, declared by name and a tenant's by id, in the order <see cref="RoleSet"/> displays them.</summary>
    internal RoleSet Set(IEnumerable<string>? names, IEnumerable<Guid>? tenant = null) =>
        new([.. names?.Select(n => (MembershipRole)new DeclaredRole(n)) ?? [], .. tenant?.Select(id => (MembershipRole)new TenantRole(id)) ?? []], Position);

    /// <summary>
    /// The roles a member's unit of work pinned, and what they grant together: each declared one's words, and each tenant one's
    /// stored words still assignable.
    /// </summary>
    internal HeldRoles Held(PinnedRoles pinned)
    {
        var direct = Set(pinned.Declared, pinned.Tenant);
        var inherited = Set(pinned.ParentDeclared, pinned.ParentTenant);
        var access = new HashSet<string>(direct.Concat(inherited).OfType<DeclaredRole>().SelectMany(r => GrantsOf(r.Name)), StringComparer.Ordinal);
        access.UnionWith(TenantGrants(pinned.TenantAccess));
        return new HeldRoles(direct, inherited, access.ToFrozenSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// A set a caller asked for, copied before anything checks it, so what's checked is what's written: refused as
    /// <see cref="Copied"/> refuses.
    /// </summary>
    internal RoleSet Requested(IReadOnlyCollection<MembershipRole> roles, string parameter) => new(Copied(roles, parameter), Position);

    /// <summary>
    /// <paramref name="roles"/> copied, duplicates collapsed: refused when it's none, holds a null, or holds a kind of role Levee
    /// doesn't know (a record derived outside it), which no store could keep.
    /// </summary>
    internal static MembershipRole[] Copied(IReadOnlyCollection<MembershipRole> roles, string parameter)
    {
        ArgumentNullException.ThrowIfNull(roles, parameter);
        var copied = roles.ToArray();
        if (Array.Exists(copied, r => r is null))
        {
            throw new ArgumentException("A role set holds no null.", parameter);
        }
        if (Array.Find(copied, r => r is not (DeclaredRole or TenantRole)) is { } unknown)
        {
            throw new ArgumentException($"A role set holds a {unknown.GetType().Name}, a kind of role Levee doesn't know: name a declared role (a DeclaredRole, or its name) or a tenant's (a TenantRole).", parameter);
        }
        return copied.Length == 0
            ? throw new ArgumentException("A membership holds at least one role: revoke it to take every role away.", parameter)
            : [.. copied.Distinct()];
    }

    /// <summary>
    /// Where a role is shown: declared ones in declared order, the top first, then a tenant's by id, then any no longer declared,
    /// by name.
    /// </summary>
    private (int, string) Position(MembershipRole role) => role switch
    {
        DeclaredRole declared when _roles.FindIndex(r => r.Role == declared.Name) is >= 0 and var at => (at, ""),
        TenantRole => (int.MaxValue - 1, role.ToString()),
        _ => (int.MaxValue, role.ToString()),
    };
}

/// <summary>
/// A role a member holds in a partition, or at a parent's level: one <see cref="LeveeOptions.Membership"/> declares, a
/// <see cref="DeclaredRole"/>, by its name, written as its name where a role is asked for (<c>GrantAsync(subject, ["owner"], ct)</c>);
/// or one a tenant defined (<see cref="ITenantRoles"/>), a <see cref="TenantRole"/>, by its id.
/// </summary>
public abstract record MembershipRole
{
    private protected MembershipRole()
    {
    }

    /// <summary>The declared role named <paramref name="declared"/>.</summary>
    public static implicit operator MembershipRole(string declared) => new DeclaredRole(declared);
}

/// <summary>A role <see cref="LeveeOptions.Membership"/> declares, by the name it's declared with.</summary>
public sealed record DeclaredRole : MembershipRole
{
    public DeclaredRole(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Its name, as declared.</summary>
    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>
/// A role a tenant defined (<see cref="ITenantRoles"/>), by its id: what it grants is the data's, read as each call opens, so
/// an edit holds from the next.
/// </summary>
public sealed record TenantRole : MembershipRole
{
    public TenantRole(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A tenant role is named by the id it was defined with, never the empty one.", nameof(id));
        }
        Id = id;
    }

    /// <summary>Its id, as <see cref="ITenantRoles.DefineAsync(string, IReadOnlyCollection{string}, CancellationToken)"/> answered it.</summary>
    public Guid Id { get; }

    public override string ToString() => Id.ToString();
}

/// <summary>
/// A set of roles as Levee hands it out and acts on it: copied once, never changed, equal to another holding the same roles in
/// any order, enumerated in the order it's shown (<see cref="MembershipRoles"/>).
/// </summary>
internal sealed class RoleSet : IReadOnlySet<MembershipRole>, IEquatable<RoleSet>
{
    private readonly MembershipRole[] _shown;
    private readonly HashSet<MembershipRole> _held;
    private readonly Func<MembershipRole, (int, string)> _position;

    public RoleSet(IEnumerable<MembershipRole> roles, Func<MembershipRole, (int, string)> position)
    {
        _held = [.. roles];
        _position = position;
        _shown = [.. _held.OrderBy(r => position(r).Item1).ThenBy(r => position(r).Item2, StringComparer.Ordinal).ThenBy(r => r.ToString(), StringComparer.Ordinal)];
    }

    public static RoleSet Empty { get; } = new([], _ => (0, ""));

    public int Count => _shown.Length;

    /// <summary>The declared roles' names in ordinal order: what the store keeps, and what a binding hashes.</summary>
    public string[] DeclaredNames => [.. _held.OfType<DeclaredRole>().Select(r => r.Name).Order(StringComparer.Ordinal)];

    /// <summary>The tenant roles' ids in one order: what the store keeps, and what a binding hashes.</summary>
    public Guid[] TenantIds => [.. _held.OfType<TenantRole>().Select(r => r.Id).Order()];

    /// <summary>Both sets' roles, shown in the order this one shows its own.</summary>
    public RoleSet Union(RoleSet other) => other.Count == 0 ? this : Count == 0 ? other : new(_held.Concat(other._held), _position);

    public bool Contains(MembershipRole item) => _held.Contains(item);

    public bool IsProperSubsetOf(IEnumerable<MembershipRole> other) => _held.IsProperSubsetOf(other);

    public bool IsProperSupersetOf(IEnumerable<MembershipRole> other) => _held.IsProperSupersetOf(other);

    public bool IsSubsetOf(IEnumerable<MembershipRole> other) => _held.IsSubsetOf(other);

    public bool IsSupersetOf(IEnumerable<MembershipRole> other) => _held.IsSupersetOf(other);

    public bool Overlaps(IEnumerable<MembershipRole> other) => _held.Overlaps(other);

    public bool SetEquals(IEnumerable<MembershipRole> other) => _held.SetEquals(other);

    public IEnumerator<MembershipRole> GetEnumerator() => ((IEnumerable<MembershipRole>)_shown).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(RoleSet? other) => other is not null && _held.SetEquals(other._held);

    public override bool Equals(object? obj) => obj is RoleSet other && Equals(other);

    public override int GetHashCode() => _held.Aggregate(0, (hash, role) => hash ^ role.GetHashCode());

    public override string ToString() => string.Join(", ", _shown.Select(r => r.ToString()));
}

/// <summary>
/// The roles a member's unit of work pinned: their own here, and those their parent's membership gives (none at a parent's own
/// level), kept apart; and what they grant together, <paramref name="Access"/>, read in the same look. Equal by the sets'
/// contents, so a tenant role whose words changed under the same id is another view.
/// </summary>
internal sealed record HeldRoles(RoleSet Direct, RoleSet Inherited, IReadOnlySet<string> Access)
{
    public RoleSet All { get; } = Direct.Union(Inherited);

    /// <summary>Each set by its names and ids, and what they grant, each in one order, for a digest that's the same however they were read.</summary>
    public string[][] Bound =>
    [
        Direct.DeclaredNames, [.. Direct.TenantIds.Select(id => id.ToString())],
        Inherited.DeclaredNames, [.. Inherited.TenantIds.Select(id => id.ToString())],
        [.. Access.Order(StringComparer.Ordinal)],
    ];

    public bool Equals(HeldRoles? other) =>
        other is not null && Direct.Equals(other.Direct) && Inherited.Equals(other.Inherited) && Access.SetEquals(other.Access);

    public override int GetHashCode() => HashCode.Combine(Direct, Inherited, Access.Count);
}

/// <summary>
/// What the store's pin answered for a member, as it keeps it: their declared roles and tenant roles here (null declared where
/// they hold no row), their parent's likewise, and the words the tenant roles among them store, those granting here alone.
/// </summary>
internal sealed record PinnedRoles(string[]? Declared, Guid[] Tenant, string[]? ParentDeclared, Guid[] ParentTenant, string[] TenantAccess)
{
    /// <summary>Whether the pin found a membership here at all, the member's own or their parent's.</summary>
    public bool Member => Declared is not null || ParentDeclared is not null;
}

/// <summary>
/// On an app's principal record: which caller Levee's identity provider signs in it stands for, so the mapping from a
/// token's claims to it is generated (<c>LeveeSignIn.Principal</c>, in <c>Levee.Generated</c>, where the records are), never
/// written by hand. One record per kind, in Composition or the Host (LEVEE044).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "Internal records in Composition (public in the Host if none), each (string Subject): [SignedIn(Caller.Person)] IMemberPrincipal; Caller.Staff with Kind => SubjectKind.Operator; Caller.Guest IGuestPrincipal adding string ScopeKey; a credential's kind adds IReadOnlySet<string> Access, its words, and IAccessLimitedPrincipal: Caller.Platform, Caller.Client IScopedPrincipal adding string ScopeKey, Caller.ParentClient IParentScopedPrincipal adding string ParentKey; a person, staff or guest string SessionId if needed; mapped by app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)).",
    Index = "`[SignedIn]` principal records",
    Doc = "LEVEE044")]
public sealed class SignedInAttribute(Caller caller) : Attribute
{
    public Caller Caller { get; } = caller;
}

/// <summary>Who a token Levee's identity provider issued was issued to, as its <c>levee_caller</c> claim names it.</summary>
public enum Caller
{
    /// <summary>A person, signed in with a password, a passkey or an external login: an <see cref="IMemberPrincipal"/>.</summary>
    Person,

    /// <summary>A server's client, bound to the one scope it was registered for: an <see cref="IScopedPrincipal"/>.</summary>
    Client,

    /// <summary>The platform's own client (a back-office server), registered as the platform's.</summary>
    Platform,

    /// <summary>
    /// A visitor who hasn't verified who they are, held to a partition of its own (its subject): an
    /// <see cref="IGuestPrincipal"/>. Verifying makes it a person, and what it made moves to them in the operation the app declares.
    /// </summary>
    Guest,

    /// <summary>
    /// A third-party client a member consented to, acting for them: an <see cref="IDelegatePrincipal"/>, held to the partition
    /// the member chose and the access words they consented to.
    /// </summary>
    Delegate,

    /// <summary>
    /// The platform's own staff, signed in as people are, decided per sign-in by the app (<c>o.SignIn.Decides</c>): no
    /// <see cref="IMemberPrincipal"/>, holding no membership, granted by the access policy, its <see cref="Principal.Kind"/>
    /// <see cref="SubjectKind.Operator"/>.
    /// </summary>
    Staff,

    /// <summary>
    /// A server's client registered at a parent's level (an organization's), reaching each partition under that parent that a
    /// call names: an <see cref="IParentScopedPrincipal"/>.
    /// </summary>
    ParentClient,

    /// <summary>
    /// A third-party client the platform's staff connected, acting for them: an <see cref="IStaffDelegatePrincipal"/>, held to
    /// the access words they selected, to the staff grant they signed in under and to their connection, which a fresh sign-in
    /// began; no membership, no scope, its <see cref="Principal.Kind"/> <see cref="SubjectKind.Operator"/>.
    /// </summary>
    StaffDelegate,

    /// <summary>
    /// A third-party client a member consented to at a parent (an organization), acting for them in every partition under it
    /// and at its own level: an <see cref="IParentDelegatePrincipal"/>, held on every call to the member's membership of that
    /// parent as it is then, the partition's parent as it is then, their roles there and the access words they consented to.
    /// </summary>
    ParentDelegate,
}

/// <summary>
/// What the app's sign-in decision answers for an attempt to sign into one of its clients (Levee.Identity's
/// <c>o.SignIn.Decides</c>): refused, or the kind of caller the tokens it issues name. A person's attempt is admitted as a
/// <see cref="Person"/> or <see cref="Staff"/>, a guest's only as a <see cref="Guest"/>; any other answer refuses it.
/// </summary>
public enum SignInAs
{
    /// <summary>Not into this client: the default, so an answer the handler never set refuses.</summary>
    Refused,

    /// <summary>A person, held to their memberships (<see cref="Caller.Person"/>).</summary>
    Person,

    /// <summary>The platform's own staff (<see cref="Caller.Staff"/>), granted by the access policy, holding no membership.</summary>
    Staff,

    /// <summary>A guest, still held to its own partition (<see cref="Caller.Guest"/>).</summary>
    Guest,
}

/// <summary>
/// What the app answers for a code its vendor made and checks (Levee.Identity's <c>o.SignIn.EmailCodes(send, check)</c>,
/// <c>SmsCodes(send, check)</c>). Where the vendor couldn't be asked, answer its failure instead: no verdict, so no guess is
/// counted against the account.
/// </summary>
public enum SignInCodeVerdict
{
    /// <summary>Not the code: counted towards the lockout of the account holding the address. The default, so an answer the handler never set refuses.</summary>
    Wrong,

    /// <summary>The code the vendor sent for exactly the reference asked about.</summary>
    Right,

    /// <summary>No code of the vendor's is live for the reference (expired, used, or out of the vendor's own tries): no one's guess to count.</summary>
    Expired,
}

/// <summary>The claims Levee's identity provider issues and its generated mapping reads: Levee's vocabulary, never the app's.</summary>
public static class LeveeClaims
{
    /// <summary>Who the token was issued to, an opaque id: a user's or a client's.</summary>
    public const string Subject = "sub";

    /// <summary>Which <see cref="Levee.Caller"/> it was issued to: <c>person</c>, <c>staff</c>, <c>client</c>, <c>parent_client</c>, <c>platform</c>, <c>guest</c>, <c>delegate</c>, <c>staff_delegate</c> or <c>parent_delegate</c>.</summary>
    public const string Caller = "levee_caller";

    /// <summary>A client's scope key, the one it was registered for; a guest's, its own partition.</summary>
    public const string Scope = "levee_scope";

    /// <summary>An access word a client's or a key's credential was issued, one claim each: what the dispatcher holds it to.</summary>
    public const string Access = "levee_access";

    /// <summary>
    /// The provider's sign-in a person's, staff's or guest's token came from (OpenID Connect's <c>sid</c>): the same across its
    /// refreshes, another for each sign-in; a device's approval is a session of its own.
    /// </summary>
    public const string SessionId = "sid";

    /// <summary>A delegate's client: the id of the third-party client acting for the member, or for the staff who connected it.</summary>
    public const string Client = "levee_client";

    /// <summary>A parent's client's parent, the one it was registered at; a parent's delegate's, the one its member consented at (an organization's id).</summary>
    public const string Parent = "levee_parent";

    /// <summary>The holder a key was issued for (a source, an agent), its caller then that holder inside its scope; none for a key of the scope's own.</summary>
    public const string Holder = "levee_holder";

    /// <summary>
    /// A guest's identity token, naming the web that made it server-to-server: what a web reads before keeping the guest, so a
    /// provider of a release before, which made the guest without marking it the web's, never leaves a guest no merge can take.
    /// </summary>
    internal const string WebGuest = "levee_web_guest";

    /// <summary>
    /// A person's or staff's identity token, naming the first-party client whose server signed them in with a verified address
    /// (no browser at the provider): carried through every refresh, so the web ends that session server-to-server.
    /// </summary>
    internal const string FirstParty = "levee_first_party";

    /// <summary><see cref="Levee.Caller"/> as the claim writes it.</summary>
    public static string Of(Caller caller) => caller switch
    {
        Levee.Caller.Person => "person",
        Levee.Caller.Client => "client",
        Levee.Caller.Platform => "platform",
        Levee.Caller.Guest => "guest",
        Levee.Caller.Staff => "staff",
        Levee.Caller.Delegate => "delegate",
        Levee.Caller.ParentClient => "parent_client",
        Levee.Caller.StaffDelegate => "staff_delegate",
        Levee.Caller.ParentDelegate => "parent_delegate",
        _ => throw new ArgumentOutOfRangeException(nameof(caller)),
    };

    /// <summary>The <see cref="Levee.Caller"/> a claim's value names, or null for none.</summary>
    internal static Caller? Parse(string? value) => value switch
    {
        "person" => Levee.Caller.Person,
        "client" => Levee.Caller.Client,
        "platform" => Levee.Caller.Platform,
        "guest" => Levee.Caller.Guest,
        "staff" => Levee.Caller.Staff,
        "delegate" => Levee.Caller.Delegate,
        "parent_client" => Levee.Caller.ParentClient,
        "staff_delegate" => Levee.Caller.StaffDelegate,
        "parent_delegate" => Levee.Caller.ParentDelegate,
        _ => null,
    };
}

internal static class MembershipChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Undeclared = new(Area,
        "{0} ran as {1} and asked for a partition's membership, and no membership roles are declared, so none grants anything. "
        + "Fix: declare the roles once where the app composes, services.AddLeveeOperations(configuration, o => o.Membership(m => m.Role(\"<YourTopRole>\", \"<YourAccess>\"))), "
        + "the first the role no partition is left without.");

    public static readonly RunTimeCheck UndeclaredRole = new(Area,
        "{0} granted the role '{1}', which LeveeOptions.Membership doesn't declare, so it would grant nothing. "
        + "Fix: grant one of the declared roles ({2}), or declare it with the access it grants.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IMemberships was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: change memberships in the handler of the partition's write, awaited before it returns.");

    public static readonly RunTimeCheck MineUnmembered = new(Area,
        "{0} asked IMemberships for its caller's own memberships as {1}, which isn't a member (IMemberPrincipal): only a person signed in has partitions of their own. "
        + "Fix: send the read as the member the Host made from the token (LeveeSignIn.Principal), and grant other callers what they reach by the access policy.");

    public static readonly RunTimeCheck MineScoped = new(Area,
        "{0} asked IMemberships for its caller's own memberships from a scope: they're the caller's across every partition, read before it's in any. "
        + "Fix: declare the read [Operation(..., Unscoped = true)], with no scope key.");

    public static readonly RunTimeCheck MineCached = new(Area,
        "{0} asked IMemberships for its caller's own memberships from a [Cached] read, and no write's generation covers every partition a member is in, so a kept answer would outlive a grant. "
        + "Fix: take [Cached] off the read; it costs one lookup by the caller's subject.");

    public static readonly RunTimeCheck OutsidePartition = new(Area,
        "{0} asked IMemberships to {1} {2}: a membership is a partition's or, at its level, a parent's. "
        + "Fix: {3}.");

    public static readonly RunTimeCheck ParentLevelJob = new(Area,
        "{0} is enqueued, and it runs at a parent's level (Level = ScopeLevel.Parent), held to the parent by the unit of work as it's sent, which nothing keeps with a job. "
        + "Fix: send it as the caller does, or enqueue a partition's operation instead.");

    public static readonly RunTimeCheck AtParentWrite = new(Area,
        "{0} writes at its parent's level, which writes the parent's own rows and its memberships and nothing kept under a scope's key, and it {1}. "
        + "Fix: {2}.");

    public static readonly RunTimeCheck ParentWriteSent = new(Area,
        "{0} sends {1}, a write at a parent's level, from inside its own operation, which holds its caller's memberships until it commits, so the write could wait on it forever. "
        + "Fix: send {1} from the caller, as its own request, before or after {0}.");

    public static readonly RunTimeCheck ChangedByJoin = new(Area,
        "{0} joins its caller by an invitation (Joins = Join.Invited) and asked to {1}: the accepting write joins and does nothing else, so no invitation grants more than it names. "
        + "Fix: {1} from a member's own write, whose role there grants it.");

    public static readonly RunTimeCheck ParentNamedOutsidePlatform = new(Area,
        "{0} asked {1} to {2} the parent {3} by its key, which is the platform's to do, from an operation across every scope (Platform = true){4}. "
        + "Fix: {5}.");

    public static readonly RunTimeCheck ParentNamedSent = new(Area,
        "{0} asked {1} to {2} the parent {3}, and it was sent from inside {4}, whose transaction may hold the parent's turn until it commits, so the change could wait on it forever. "
        + "Fix: make the change in {4}'s own handler, which shares its transaction, or send {0} from the caller as its own request.");

    public static readonly RunTimeCheck ParentTurnHeldSend = new(Area,
        "{0} changed a parent's membership or invitations by naming it, which holds the parent's turn and the rows it changed until {0} commits, and it sends {1}, a write, whose own transaction could wait on them forever. "
        + "Fix: send {1} from the caller once {0} has committed, or before {0} names the parent.");

    public static readonly RunTimeCheck DirectoryOutsidePlatform = new(Area,
        "{0} asked IMemberships for the membership directory, every parent's, which is the platform's to read, from an operation across every scope (Platform = true). "
        + "Fix: list the parents from a platform operation, [Operation(..., Platform = true)]; a member lists their own with MineAsync, from an unscoped read.");

    public static readonly RunTimeCheck Unimplemented = new(Area,
        "{0} implements {1} without it: Levee's own is registered where the app composes its store (AddLeveePostgres). "
        + "Fix: implement {1} in {0}, or take Levee's IMemberships in place of the app's own.");

    public static readonly RunTimeCheck TenantRolesUnassignable = new(Area,
        "{0} asked ITenantRoles to {1} a role, and LeveeOptions.Membership lets a tenant hand out no access word, so a role a tenant defines would grant nothing. "
        + "Fix: declare the words a tenant's role may grant where the app composes, o.Membership(m => m.Role(...).Assignable(\"<YourAccess>\", ...)).");

    public static readonly RunTimeCheck TenantRolesOutsideHandler = new(Area,
        "ITenantRoles was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: change a tenant's roles in the handler of the write at their home's level, awaited before it returns.");

    public static readonly RunTimeCheck TenantRolesOutside = new(Area,
        "{0} asked ITenantRoles to {1} {2}: a tenant's role is defined at a partition with no parent, or at its level, a parent's. "
        + "Fix: {3}.");

    public static readonly RunTimeCheck TenantRolesCached = new(Area,
        "{0} asked ITenantRoles for the roles here from a [Cached] read, and a role an organization edits reaches every partition under it, so a kept answer would outlive the edit. "
        + "Fix: take [Cached] off the read; it costs one lookup.");

    public static readonly StartupCheck AssignableUndeclared = new(Area,
        "LeveeOptions.Membership lets a tenant's role grant '{0}' (Assignable), which no operation declares, so no role a tenant defines could do anything with it. "
        + "Fix: name the access word of an operation the app declares, or take it off Assignable.");

    public static readonly RunTimeCheck EndUndeclared = new(Area,
        "{0} asked IMemberships to end its partition without declaring it: the write that ends a partition holds it from every other write as its unit of work opens, which only its declaration does. "
        + "Fix: declare it [Operation(\"{0}\", \"<your-access>\", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)], its input an IScopedOperation whose ScopeKey is the partition.");

    public static readonly RunTimeCheck EndOutsidePartition = new(Area,
        "{0} asked IMemberships to end {1}: a partition is ended whole, from a write at its own key, never a mode or subscope of it (the part after the key's first ':'). "
        + "Fix: send {0} with the partition's own key as its ScopeKey{2}.");

    public static readonly RunTimeCheck EndByHeld = new(Area,
        "{0} asked IMemberships to end its partition as {1}, a caller {2}, which reaches a part of it, never all of it. "
        + "Fix: end it as a caller bound to the partition whole, a person who's its member or a credential issued at its own key with no holder.");

    public static readonly RunTimeCheck EndSent = new(Area,
        "{0} ends its partition, and it was sent from inside {1}, whose transaction may hold the partition until it commits, so the ending would wait on it. "
        + "Fix: send {0} from the caller, as its own request, once {1} has committed.");

    public static readonly RunTimeCheck EndingSends = new(Area,
        "{0} ends its partition, which holds the partition from every other write until it commits, and it sends {1}, a write, which would wait on it. "
        + "Fix: do what {1} does to the partition in {0}'s own handler, which shares its transaction; send {1} from the caller once {0} has committed where it's another partition's.");

    public static readonly RunTimeCheck FoundParentOutsidePlatform = new(Area,
        "{0} asked IMemberships to found the parent {1} as {2}, and a parent's first member is made by the platform's write, the one that makes the parent's row (Platform = true). "
        + "Fix: call FoundParentAsync from the platform operation that creates the parent; later members are granted and invited by its members, at its level.");
}

/// <summary>Each word a tenant's role may grant (<see cref="MembershipRoles.Assignable"/>) an operation's, as a Host starts.</summary>
internal sealed class AssignableAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var declared = services.GetRequiredService<OperationCatalog>().All.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<string>>([.. services.GetRequiredService<LeveeOptions>().Roles.AssignableAccess
            .Where(w => !declared.Contains(w)).Order(StringComparer.Ordinal).Select(w => MembershipChecks.AssignableUndeclared.Format(w))]);
    }
}
