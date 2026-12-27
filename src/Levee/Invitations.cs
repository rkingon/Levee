using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// Invitations to the operation's partition, by address: Levee's one table, each naming an address (an email, a phone number)
/// and the roles it grants, until it's accepted, declined, revoked or expires. Accepting is the invitee's own write, declared
/// <c>Joins = Join.Invited</c>, by a person one of whose verified addresses it names (<see cref="IVerifiedAddresses"/>); who
/// holds an address is never looked up as it's invited, so inviting one no one holds reads the same.
/// </summary>
[Brief("Who may do what",
    Shape = "IInvitations in the partition's write: InviteAsync(address, [\"<YourRole>\", ...], expiresAt), RevokeAsync(id), ListAsync(); the invitee's MineAsync(), DeclineAsync(id) and accepting write (Joins = Join.Invited) against IVerifiedAddresses. Email: o.Invitations(i => i.Deliver(invite => new <YourSendInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(\", \", invite.Roles), invite.Expires, invite.InvitedBy))), with the Levee.Invitations package referenced where the app's context is.",
    Index = "`IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's",
    Doc = "docs/security.md#An invitation by address")]
[ProvidedByModule("Levee.Invitations")]
public interface IInvitations
{
    /// <summary>
    /// Invites <paramref name="address"/> to the operation's partition holding <paramref name="roles"/> (duplicates collapsed, at
    /// least one) until <paramref name="expiresAt"/>: from a partition's write, or to the parent from a member's write at its
    /// level. An address already invited and not yet answered is invited again, the same invitation refreshed with these roles.
    /// Refused with <see cref="LeveeErrors.InvalidInput"/> for an address that's no email or phone number, and
    /// <see cref="LeveeErrors.AccessBeyondIssuer"/> for a role granting what its caller doesn't hold (a member, by what its roles
    /// here grant together; a credential, by its access; one bound to a scope key, at all). With a delivery declared, its operation is
    /// enqueued with it, as the platform (<see cref="InvitationSender.Subject"/>), its inviter named in its input.
    /// </summary>
    Task<Result<Invitation>> InviteAsync(string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>
    /// Revokes the partition's invitation <paramref name="id"/>, or at a parent's level the parent's: false when it has none of
    /// that id still pending. From a write there.
    /// </summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// The partition's invitations, each with its state, from an operation in the partition, never a [Cached] one; at a parent's
    /// level the parent's, from a member's operation there.
    /// </summary>
    Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken ct);

    /// <summary>
    /// The invitations pending for the calling person's verified addresses, across every partition and parent, each with its
    /// <see cref="PendingInvitation.Level"/>: from an unscoped read a member (<see cref="IMemberPrincipal"/>) sends, never a [Cached] one.
    /// </summary>
    Task<IReadOnlyList<PendingInvitation>> MineAsync(CancellationToken ct);

    /// <summary>
    /// Declines the invitation <paramref name="id"/> to one of the calling person's verified addresses: from an unscoped write a
    /// member sends. False when none of theirs is pending by that id.
    /// </summary>
    Task<bool> DeclineAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Invites <paramref name="address"/> to <paramref name="parent"/> holding <paramref name="roles"/> until <paramref name="expiresAt"/>:
    /// from a platform write, never one sent from inside another operation, refused as <see cref="InviteAsync(string, IReadOnlyCollection{MembershipRole}, DateTimeOffset, CancellationToken)"/>
    /// refuses. A parent with no member yet is invited its first owner this way, by address, holding the top role: accepting it
    /// (<c>Joins = Join.Invited</c> at the parent's level) makes them its owner. Delivered through <c>DeliverToParents</c>, its
    /// inviter the platform's caller.
    /// </summary>
    Task<Result<Invitation>> InviteAsync(string parent, string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>
    /// Revokes <paramref name="parent"/>'s invitation <paramref name="id"/>: false when it has none of that id still pending. From
    /// a platform write, never one sent from inside another operation.
    /// </summary>
    Task<bool> RevokeAsync(string parent, Guid id, CancellationToken ct);

    /// <summary>
    /// <paramref name="parent"/>'s invitations, each with its state: from a platform operation (<c>Platform = true</c>), read or
    /// write, whoever the access policy lets send it (staff, the platform's client, the system).
    /// </summary>
    Task<IReadOnlyList<Invitation>> ListAsync(string parent, CancellationToken ct);
}

/// <summary>
/// An accepting write (<c>Joins = Join.Invited</c>) that names the invitation it accepts, the id its email linked to: where that
/// invitation is pending in the partition to an address the person doesn't hold, it's refused
/// <see cref="LeveeErrors.InvitationAnotherAddress"/>, its message naming the address masked, so the app can say they're signed
/// in as another account; anything else is accepted, or refused <see cref="LeveeErrors.Uninvited"/>, as an accept that names
/// none is. Only who holds the id learns anything of it. A parent's invitation is accepted as one that names none.
/// </summary>
[Brief("Who may do what",
    Shape = "The invitee's accepting write names the invitation its email's link carried: record AcceptInvitation(string Tenant, Guid? Invitation) : IOperation<YourTenant>, IScopedOperation, IAcceptsInvitation, with Joins = Join.Invited; signed in as another account, it's refused invitation.another_address, the invited address masked in its message.",
    Index = "`IAcceptsInvitation` on an invitation's accept, which tells the wrong account so",
    Doc = "docs/sign-in.md#Invite-only")]
public interface IAcceptsInvitation
{
    /// <summary>The invitation's id, as its delivery carried it (<see cref="InvitationDelivery.Id"/>); null names none.</summary>
    Guid? Invitation { get; }
}

/// <summary>An invitation of the partition, as its members see it, and the roles accepting it grants.</summary>
public sealed record Invitation(Guid Id, [property: Personal] string Address, IReadOnlySet<MembershipRole> Roles, string InvitedBy, DateTimeOffset InvitedAt, DateTimeOffset ExpiresAt,
    InvitationState State, DateTimeOffset? EndedAt);

/// <summary>An invitation pending for the caller, as the invitee sees it: <c>Partition</c> the parent's key at <see cref="ScopeLevel.Parent"/>.</summary>
public sealed record PendingInvitation(Guid Id, string Partition, IReadOnlySet<MembershipRole> Roles, DateTimeOffset ExpiresAt)
{
    /// <summary>Whether it's to a partition or to a parent, which is accepted at the parent's level.</summary>
    public ScopeLevel Level { get; init; }
}

/// <summary>Where an invitation is: pending until it's answered, revoked, or past its expiry.</summary>
public enum InvitationState
{
    Pending,
    Accepted,
    Declined,
    Revoked,
    Expired,
}

/// <summary>
/// An invitation to deliver, as the app's declared operation is made from it: to <see cref="Address"/>, to join
/// <see cref="Partition"/> holding <see cref="Roles"/>, until <see cref="Expires"/>, invited by <see cref="InvitedBy"/> (their subject).
/// <see cref="Id"/> is the invitation's, the same for each refresh of it. It's sent as the platform
/// (<see cref="InvitationSender.Subject"/>), so it goes whatever becomes of its inviter.
/// </summary>
public sealed record InvitationDelivery(Guid Id, string Address, string Partition, IReadOnlySet<MembershipRole> Roles, DateTimeOffset Expires, string InvitedBy)
{
    /// <summary>
    /// <see cref="ScopeLevel.Parent"/> for an invitation to a parent, delivered through <c>DeliverToParents</c>, its
    /// <see cref="Partition"/> the parent's key.
    /// </summary>
    public ScopeLevel Level { get; init; }

    /// <summary>
    /// Each of <see cref="Roles"/> by name, in the order it shows them: a declared one's as declared, a tenant's as it was named
    /// when invited, so an email never shows an id.
    /// </summary>
    public IReadOnlyList<string> RoleNames { get; init; } = [];
}

/// <summary>Who an invitation's email is sent as: the platform, named so the access policy grants it the delivery alone.</summary>
public static class InvitationSender
{
    /// <summary>The subject of the <see cref="SystemPrincipal"/> each delivery is enqueued as, and of the job it runs as.</summary>
    public const string Subject = "levee.invitations";

    internal static SystemPrincipal Principal { get; } = new(Subject);
}

/// <summary>
/// The verified addresses (an email, a phone number) of a person: what an invitation is matched against and
/// <see cref="ICallerAddresses"/> answers, only ever those confirmed on their account, or vouched for by a provider the app
/// trusts to, never one given and not proved. Levee.Identity's, registered where the Host serves sign-in (<c>o.Identity</c> in <c>AddLeveeHost</c>); an app on another
/// provider reads them from its caller (<c>AddLeveeVerifiedAddresses</c>), each vouched. Levee alone asks, for the calling person.
/// </summary>
public interface IVerifiedAddresses
{
    Task<IReadOnlyList<VerifiedAddress>> OfAsync(VerifiedAddressRequest request, CancellationToken ct);
}

/// <summary>Whose verified addresses Levee asks for: the calling person's, made by Levee alone.</summary>
public sealed class VerifiedAddressRequest
{
    internal VerifiedAddressRequest(Principal principal)
    {
        Principal = principal;
        Subject = principal.Subject;
    }

    /// <summary>The person's subject, the token's <c>sub</c>.</summary>
    public string Subject { get; }

    /// <summary>The person as the Host made them from their credential: what a provider's claims verified, carried on its record.</summary>
    public Principal Principal { get; }
}

[Brief("Who may do what",
    Shape = "Signed in by another provider: services.AddLeveeVerifiedAddresses<YourMember>(m => [m.<YourVerifiedEmail>]), the Host's record carrying only what the provider verified.",
    Index = "`AddLeveeVerifiedAddresses` in the Host, off Levee.Identity",
    Doc = "docs/security.md#Verified addresses")]
public static class VerifiedAddressesServiceCollectionExtensions
{
    /// <summary>
    /// The verified addresses an invitation is matched against and <see cref="ICallerAddresses"/> answers, read from the caller
    /// as the Host made it: for an app whose people sign in with another provider, whose delegate puts on
    /// <typeparamref name="TPrincipal"/> only the addresses the provider verified (its <c>email</c> where <c>email_verified</c> is
    /// true), each the provider's word (<see cref="AddressVerification.Vouched"/>). A caller of any other record has none. Read
    /// from the caller, not the request, so a send through the dispatcher (a test's, a job's) is matched as a request is.
    /// </summary>
    public static IServiceCollection AddLeveeVerifiedAddresses<TPrincipal>(this IServiceCollection services, Func<TPrincipal, IEnumerable<string?>> addresses)
        where TPrincipal : Principal
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(addresses);
        return services.AddSingleton<IVerifiedAddresses>(new CallerVerifiedAddresses<TPrincipal>(addresses));
    }
}

/// <summary>The addresses the app's delegate reads from a caller of its record; none from any other.</summary>
internal sealed class CallerVerifiedAddresses<TPrincipal>(Func<TPrincipal, IEnumerable<string?>> addresses) : IVerifiedAddresses
    where TPrincipal : Principal
{
    public Task<IReadOnlyList<VerifiedAddress>> OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IReadOnlyList<VerifiedAddress>>(request.Principal is TPrincipal caller
            ? [.. addresses(caller).OfType<string>().Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => new VerifiedAddress(a, AddressVerification.Vouched))]
            : []);
    }
}

/// <summary>The calling person's verified addresses, canonical, from the registered provider: Levee's to ask, for them alone.</summary>
internal static class VerifiedAddresses
{
    public static async Task<string[]> OfAsync(IServiceProvider services, Principal person, string operation, CancellationToken ct)
    {
        var provider = services.GetService<IVerifiedAddresses>()
            ?? throw new InvalidOperationException(AddressChecks.NoVerifiedAddresses.Format(operation));
        var addresses = await provider.OfAsync(new VerifiedAddressRequest(person), ct);
        return [.. addresses.Select(a => Addresses.Canonical(a?.Address)).OfType<string>().Distinct(StringComparer.Ordinal)];
    }
}

/// <summary>Levee.Invitations' port where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedInvitations(CurrentOperation current) : IInvitations
{
    public static readonly RunTimeCheck Uncomposed = new("Security",
        "{0} {1}, and the app doesn't compose Levee's invitations, so there are none to reach. "
        + "Fix: reference the Levee.Invitations package from the project that declares the app's context, <PackageReference Include=\"Levee.Invitations\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(UncomposedInvitations.Uncomposed.Format(Who, $"asked IInvitations to {what}"));

    public Task<Result<Invitation>> InviteAsync(string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct) => throw Refused("invite");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke an invitation");

    public Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken ct) => throw Refused("list invitations");

    public Task<IReadOnlyList<PendingInvitation>> MineAsync(CancellationToken ct) => throw Refused("list its own invitations");

    public Task<bool> DeclineAsync(Guid id, CancellationToken ct) => throw Refused("decline an invitation");

    public Task<Result<Invitation>> InviteAsync(string parent, string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct) => throw Refused("invite");

    public Task<bool> RevokeAsync(string parent, Guid id, CancellationToken ct) => throw Refused("revoke an invitation");

    public Task<IReadOnlyList<Invitation>> ListAsync(string parent, CancellationToken ct) => throw Refused("list invitations");
}
