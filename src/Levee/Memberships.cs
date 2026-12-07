namespace Levee;

/// <summary>
/// Who belongs to the operation's partition, with which role: Levee's one table, read by the dispatcher and by row-level
/// security, so a partition's operation admits only its members with no admission of the app's. Changed in the operation's
/// own transaction, so a membership commits or rolls back with the write that grants it.
/// </summary>
[Brief("Who may do what",
    Shape = "IMemberships in the partition's write: GrantAsync(subject, role) adds or changes a member, RevokeAsync(subject) removes one, in the operation's transaction; leaving no holder of the partition's top role is refused scope.last_owner. MineAsync() from an unscoped read lists the caller's partitions.",
    Index = "`IMemberships` in the partition's write",
    Doc = "docs/security.md#A subject in many scopes")]
public interface IMemberships
{
    /// <summary>The partition's members, each with their role. From any operation in a partition.</summary>
    Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="subject"/> a member of the operation's partition with <paramref name="role"/>, or changes their
    /// role: from a partition's write. Demoting the last holder of the top role fails the operation with
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task GrantAsync(string subject, string role, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="subject"/> from the operation's partition: from a partition's write. False when they weren't a
    /// member; removing the last holder of the top role fails the operation with <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    Task<bool> RevokeAsync(string subject, CancellationToken ct);

    /// <summary>
    /// The calling member's own partitions, each with their role: from an unscoped read a member
    /// (<see cref="IMemberPrincipal"/>) sends, before it's in any partition (a workspace switcher). Never another subject's.
    /// </summary>
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);
}

/// <summary>A member of a partition.</summary>
public sealed record PartitionMember(string Subject, string Role);

/// <summary>A partition the caller is a member of, and their role there.</summary>
public sealed record Membership(string Partition, string Role);

/// <summary>
/// The roles a partition's members hold, each with the access words it grants, declared once
/// (<see cref="LeveeOptions.Membership"/>). The first declared is the top role: no change leaves a partition without a holder.
/// </summary>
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
    /// Delivers each invitation (<see cref="IInvitations.InviteAsync"/>) through the app's own operation, so Levee picks no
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

    internal InvitationSender? Delivery { get; private set; }

    internal sealed record InvitationSender(Type Operation, Func<InvitationDelivery, IOperation<Unit>> Make);

    /// <summary>The access words <paramref name="role"/> grants.</summary>
    internal IReadOnlySet<string> GrantsOf(string role) => _roles.FirstOrDefault(r => r.Role == role).Grants ?? [];

    /// <summary>The top role, which no change leaves a partition without; null when none is declared.</summary>
    internal string? Top => _roles.Count > 0 ? _roles[0].Role : null;

    internal IEnumerable<string> Names => _roles.Select(r => r.Role);

    internal bool Declares(string role) => _roles.Any(r => r.Role == role);

    internal bool Grants(string role, string access) => _roles.Any(r => r.Role == role && r.Grants.Contains(access));
}

/// <summary>
/// On an app's principal record: which caller Levee's identity provider signs in it stands for, so the mapping from a
/// token's claims to it is generated (<c>LeveeSignIn.Principal</c>), never written by hand. One record per kind, in
/// Composition or the Host (LEVEE044).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("Signing people in, in production (staff, members, customers: a password, a passkey, an external login)",
    Shape = "The app's principal records: [SignedIn(Caller.Person)] (IMemberPrincipal, (string Subject)), [SignedIn(Caller.Staff)] ((string Subject), Kind => SubjectKind.Operator, no membership: the policy grants it), [SignedIn(Caller.Client)] (IScopedPrincipal, (string Subject, string ScopeKey)), [SignedIn(Caller.Platform)] ((string Subject)), [SignedIn(Caller.Guest)] (IGuestPrincipal, (string Subject, string ScopeKey)); a person's, staff's or guest's may take string SessionId too (the token's sid); internal in Composition, or public in the Host if none, mapped by app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)).",
    Index = "`[SignedIn]` on the app's principal records",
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
    /// The platform's own staff, signed in as people are, decided per sign-in by the app (<c>o.SignIn.Decides</c>): no
    /// <see cref="IMemberPrincipal"/>, holding no membership, granted by the access policy, its <see cref="Principal.Kind"/>
    /// <see cref="SubjectKind.Operator"/>.
    /// </summary>
    Staff,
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

    /// <summary>Which <see cref="Levee.Caller"/> it was issued to: <c>person</c>, <c>staff</c>, <c>client</c>, <c>platform</c> or <c>guest</c>.</summary>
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

    /// <summary><see cref="Levee.Caller"/> as the claim writes it.</summary>
    public static string Of(Caller caller) => caller switch
    {
        Levee.Caller.Person => "person",
        Levee.Caller.Client => "client",
        Levee.Caller.Platform => "platform",
        Levee.Caller.Guest => "guest",
        Levee.Caller.Staff => "staff",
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
        "{0} asked IMemberships to {1} {2}: a membership is a partition's. "
        + "Fix: {3}.");
}
