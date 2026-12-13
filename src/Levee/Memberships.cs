namespace Levee;

/// <summary>
/// Who belongs to the operation's partition, or at a parent's level to its parent, with which role: Levee's tables, read by
/// the dispatcher and by row-level security, so a partition's operation admits only its members, its parent's included, with
/// no admission of the app's. Changed in the operation's own transaction, so a membership commits or rolls back with the write
/// that grants it.
/// </summary>
[Brief("Who may do what",
    Shape = "IMemberships in the partition's write: GrantAsync(subject, role), RevokeAsync(subject) (scope.last_owner), at an organization too (Level = ScopeLevel.Parent); MineAsync() in an unscoped read; a platform write names an organization: FoundParentAsync(parent, subject), GrantAsync(parent, subject, role).",
    Index = "`IMemberships` in the partition's write",
    Doc = "docs/security.md#A subject in many scopes")]
public interface IMemberships
{
    /// <summary>
    /// The partition's own members, each with their role, from any operation in a partition (its parent's members aren't
    /// listed: they're the parent's); at a parent's level, the parent's, from a member's operation there.
    /// </summary>
    Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> a member of the operation's partition with <paramref name="role"/>, or changes their
    /// role: from a partition's write, or at a parent's level from a member's write there, of the parent. Leaving no holder of
    /// the top role fails the operation with <see cref="LeveeErrors.LastOwner"/>: in a partition, none of its own and none
    /// through its parent.
    /// </summary>
    Task GrantAsync(string subject, string role, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="subject"/> from the operation's partition, or at a parent's level from the parent: from a write
    /// there. False when they weren't a member; removing the last holder of the top role fails the operation with
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task<bool> RevokeAsync(string subject, CancellationToken ct);

    /// <summary>
    /// The calling member's own partitions and parents, each with their role and its <see cref="Membership.Level"/>: from an
    /// unscoped read a member (<see cref="IMemberPrincipal"/>) sends, before it's in any partition (a workspace switcher).
    /// Never another subject's; a partition reached through a parent is the parent's, listed once.
    /// </summary>
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> the first member of <paramref name="parent"/> (an organization), as the top role: from
    /// the platform's write that makes the parent's row (<c>Platform = true</c>), so its first owner commits with it. A parent
    /// with a member already fails the operation with <see cref="LeveeErrors.Taken"/>.
    /// </summary>
    Task FoundParentAsync(string parent, string subject, CancellationToken ct);

    /// <summary>
    /// <paramref name="parent"/>'s members, each with their role: from a platform operation (<c>Platform = true</c>), read or
    /// write, whoever the access policy lets send it (staff, the platform's client, the system).
    /// </summary>
    Task<IReadOnlyList<PartitionMember>> ListAsync(string parent, CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="parent"/> with <paramref name="role"/>, or changes their role:
    /// from a platform write, never one sent from inside another operation. Leaving the parent with no holder of the top role,
    /// its last one revoked included, fails the operation with <see cref="LeveeErrors.LastOwner"/>; a parent with none may be
    /// granted its top role.
    /// Refused with <see cref="LeveeErrors.AccessBeyondIssuer"/> for a role granting what the caller's credential doesn't hold.
    /// </summary>
    Task<Result<Unit>> GrantAsync(string parent, string subject, string role, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="subject"/> from <paramref name="parent"/>: from a platform write, never one sent from inside another
    /// operation. False when they weren't a member; removing the last holder of the top role fails the operation with
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task<bool> RevokeAsync(string parent, string subject, CancellationToken ct);
}

/// <summary>A member of a partition, or of a parent.</summary>
public sealed record PartitionMember(string Subject, string Role);

/// <summary>
/// A partition the caller is a member of, and their role there; or at <see cref="ScopeLevel.Parent"/> a parent, <c>Partition</c> its key.
/// </summary>
public sealed record Membership(string Partition, string Role)
{
    /// <summary>Whether it's a partition's membership or a parent's, which reaches every partition under it.</summary>
    public ScopeLevel Level { get; init; }
}

/// <summary>
/// The roles a partition's members hold, each with the access words it grants, declared once
/// (<see cref="LeveeOptions.Membership"/>). The first declared is the top role: no change leaves a partition without a holder.
/// </summary>
[Brief("The platform administering an organization's people, its first owner included",
    Shape = "A Platform = true write naming the organization: IInvitations.InviteAsync(organization, address, role, expiresAt), IMemberships.GrantAsync(organization, subject, role); m.ParentInvitations(...) delivers it. A back-office client holds every word the top role grants (access.beyond_issuer).",
    Index = "`IInvitations.InviteAsync(organization, ...)`, `IMemberships.GrantAsync(organization, ...)` in a platform write; `ParentInvitations`; a back office registered for the top role's words",
    Doc = "docs/security.md#The platform administers an organization")]
public sealed class MembershipRoles
{
    private readonly List<(string Role, HashSet<string> Grants)> _roles = [];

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
    /// Delivers each invitation (<see cref="IInvitations.InviteAsync(string, string, DateTimeOffset, CancellationToken)"/>) through the app's own operation, so Levee picks no
    /// vendor: <paramref name="send"/> makes it from the invitation (an internal, unscoped operation, its address a
    /// <c>[property: Personal]</c>), and Levee enqueues it as a job with the invitation, as its inviter, so it's sent only if the
    /// invitation commits. Without it, an invitee finds theirs once signed in (<see cref="IInvitations.MineAsync"/>).
    /// </summary>
    public MembershipRoles Invitations<TOperation>(Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        Delivery = new(typeof(TOperation), invitation => send(invitation));
        return this;
    }

    /// <summary>
    /// Delivers each invitation to a parent (<see cref="IInvitations.InviteAsync(string, string, DateTimeOffset, CancellationToken)"/> at a parent's level, or naming it from the platform) through the app's own
    /// operation, as <see cref="Invitations{TOperation}"/> does a partition's: made from the invitation, its
    /// <see cref="InvitationDelivery.Level"/> <see cref="ScopeLevel.Parent"/> and its <see cref="InvitationDelivery.Partition"/>
    /// the parent's key. Declared apart, so a partition's email is never sent for an organization. Without it, an invitee finds
    /// theirs once signed in.
    /// </summary>
    public MembershipRoles ParentInvitations<TOperation>(Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        ParentDelivery = new(typeof(TOperation), invitation => send(invitation));
        return this;
    }

    internal InvitationSender? Delivery { get; private set; }

    internal InvitationSender? ParentDelivery { get; private set; }

    /// <summary>Whether <paramref name="operation"/> is one an invitation is delivered through.</summary>
    internal bool Delivers(Type operation) => Delivery?.Operation == operation || ParentDelivery?.Operation == operation;

    internal sealed record InvitationSender(Type Operation, Func<InvitationDelivery, IOperation<Unit>> Make);

    /// <summary>The access words <paramref name="role"/> grants.</summary>
    internal IReadOnlySet<string> GrantsOf(string role) => _roles.FirstOrDefault(r => r.Role == role).Grants ?? [];

    /// <summary>What a member's own role and the one its parent's membership gives grant together: neither takes the other's place.</summary>
    internal IReadOnlySet<string> GrantsOf(string? role, string? parentRole) =>
        new HashSet<string>((role is null ? Enumerable.Empty<string>() : GrantsOf(role)).Concat(parentRole is null ? Enumerable.Empty<string>() : GrantsOf(parentRole)),
            StringComparer.Ordinal);

    /// <summary>Whether either of a member's roles here grants <paramref name="access"/>.</summary>
    internal bool Grants(string? role, string? parentRole, string access) =>
        (role is not null && Grants(role, access)) || (parentRole is not null && Grants(parentRole, access));

    /// <summary>The top role, which no change leaves a partition without; null when none is declared.</summary>
    internal string? Top => _roles.Count > 0 ? _roles[0].Role : null;

    internal IEnumerable<string> Names => _roles.Select(r => r.Role);

    internal bool Declares(string role) => _roles.Any(r => r.Role == role);

    internal bool Grants(string role, string access) => _roles.Any(r => r.Role == role && r.Grants.Contains(access));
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

/// <summary>The claims Levee's identity provider issues and its generated mapping reads: Levee's vocabulary, never the app's.</summary>
public static class LeveeClaims
{
    /// <summary>Who the token was issued to, an opaque id: a user's or a client's.</summary>
    public const string Subject = "sub";

    /// <summary>Which <see cref="Levee.Caller"/> it was issued to: <c>person</c>, <c>staff</c>, <c>client</c>, <c>parent_client</c>, <c>platform</c>, <c>guest</c> or <c>delegate</c>.</summary>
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

    /// <summary>A delegate's client: the id of the third-party client acting for the member.</summary>
    public const string Client = "levee_client";

    /// <summary>A parent's client's parent, the one it was registered at (an organization's id).</summary>
    public const string Parent = "levee_parent";

    /// <summary>
    /// A guest's identity token, naming the web that made it server-to-server: what a web reads before keeping the guest, so a
    /// provider of a release before, which made the guest without marking it the web's, never leaves a guest no merge can take.
    /// </summary>
    internal const string WebGuest = "levee_web_guest";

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
        _ => null,
    };
}

internal static class MembershipChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Undeclared = new(Area,
        "{0} ran as {1} and asked for a partition's membership, and no membership roles are declared, so none grants anything. "
        + "Fix: declare the roles once where the app composes, AddLevee(o => o.Membership(m => m.Role(\"<YourTopRole>\", \"<YourAccess>\"))), "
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
        "{0} writes at its parent's level, which changes the parent's memberships and invitations and nothing else, and it {1}. "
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

    public static readonly RunTimeCheck FoundParentOutsidePlatform = new(Area,
        "{0} asked IMemberships to found the parent {1} as {2}, and a parent's first member is made by the platform's write, the one that makes the parent's row (Platform = true). "
        + "Fix: call FoundParentAsync from the platform operation that creates the parent; later members are granted and invited by its members, at its level.");
}
