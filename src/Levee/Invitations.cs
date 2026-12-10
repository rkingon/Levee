using Microsoft.Extensions.DependencyInjection;
using System.Net.Mail;

namespace Levee;

/// <summary>
/// Invitations to the operation's partition, by address: Levee's one table, each naming an address (an email, a phone number)
/// and the role it grants, until it's accepted, declined, revoked or expires. Accepting is the invitee's own write, declared
/// <c>Joins = Join.Invited</c>, by a person one of whose verified addresses it names (<see cref="IVerifiedAddresses"/>); who
/// holds an address is never looked up as it's invited, so inviting one no one holds reads the same.
/// </summary>
[Brief("Who may do what",
    Shape = "IInvitations in the partition's write: InviteAsync(address, role, expiresAt), RevokeAsync(id), ListAsync(); the invitee's MineAsync(), DeclineAsync(id) and accepting write (Joins = Join.Invited) against IVerifiedAddresses. Email: o.Membership(m => m.Invitations(invite => new <YourSendInvitation>(...))).",
    Index = "`IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's",
    Doc = "docs/security.md#An invitation by address")]
public interface IInvitations
{
    /// <summary>
    /// Invites <paramref name="address"/> to the operation's partition as <paramref name="role"/> until
    /// <paramref name="expiresAt"/>: from a partition's write, or to the parent from a member's write at its level. An address
    /// already invited and not yet answered is invited again, the same invitation refreshed. Refused with <see cref="LeveeErrors.InvalidInput"/> for an address that's no email or
    /// phone number, and <see cref="LeveeErrors.AccessBeyondIssuer"/> for a role granting what its caller doesn't hold (a member,
    /// by its role here; a credential, by its access; one bound to a scope key, at all). With a delivery declared, its operation is
    /// enqueued with it, as the platform (<see cref="InvitationSender.Subject"/>), its inviter named in its input.
    /// </summary>
    Task<Result<Invitation>> InviteAsync(string address, string role, DateTimeOffset expiresAt, CancellationToken ct);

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
    /// Invites <paramref name="address"/> to <paramref name="parent"/> as <paramref name="role"/> until <paramref name="expiresAt"/>:
    /// from a platform write, never one sent from inside another operation, refused as <see cref="InviteAsync(string, string, DateTimeOffset, CancellationToken)"/>
    /// refuses. A parent with no member yet is invited its first owner this way, by address, as the top role: accepting it
    /// (<c>Joins = Join.Invited</c> at the parent's level) makes them its owner. Delivered through <c>ParentInvitations</c>, its
    /// inviter the platform's caller.
    /// </summary>
    Task<Result<Invitation>> InviteAsync(string parent, string address, string role, DateTimeOffset expiresAt, CancellationToken ct);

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

/// <summary>An invitation of the partition, as its members see it.</summary>
public sealed record Invitation(Guid Id, [property: Personal] string Address, string Role, string InvitedBy, DateTimeOffset InvitedAt, DateTimeOffset ExpiresAt,
    InvitationState State, DateTimeOffset? EndedAt);

/// <summary>An invitation pending for the caller, as the invitee sees it: <c>Partition</c> the parent's key at <see cref="ScopeLevel.Parent"/>.</summary>
public sealed record PendingInvitation(Guid Id, string Partition, string Role, DateTimeOffset ExpiresAt)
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
/// <see cref="Partition"/> as <see cref="Role"/>, until <see cref="Expires"/>, invited by <see cref="InvitedBy"/> (their subject).
/// <see cref="Id"/> is the invitation's, the same for each refresh of it. It's sent as the platform
/// (<see cref="InvitationSender.Subject"/>), so it goes whatever becomes of its inviter.
/// </summary>
public sealed record InvitationDelivery(Guid Id, string Address, string Partition, string Role, DateTimeOffset Expires, string InvitedBy)
{
    /// <summary>
    /// <see cref="ScopeLevel.Parent"/> for an invitation to a parent, delivered through <c>ParentInvitations</c>, its
    /// <see cref="Partition"/> the parent's key.
    /// </summary>
    public ScopeLevel Level { get; init; }
}

/// <summary>Who an invitation's email is sent as: the platform, named so the access policy grants it the delivery alone.</summary>
public static class InvitationSender
{
    /// <summary>The subject of the <see cref="SystemPrincipal"/> each delivery is enqueued as, and of the job it runs as.</summary>
    public const string Subject = "levee.invitations";

    internal static SystemPrincipal Principal { get; } = new(Subject);
}

/// <summary>
/// The verified addresses (an email, a phone number) of the person an invitation is matched against: only ever those confirmed,
/// or vouched for by a provider the app trusts to, never one given and not proved. Levee.Identity's, registered by
/// <c>AddLeveeIdentity</c>; an app on another provider reads them from its caller (<c>AddLeveeVerifiedAddresses</c>). Levee
/// alone asks, for the calling person.
/// </summary>
public interface IVerifiedAddresses
{
    Task<IReadOnlyList<string>> OfAsync(VerifiedAddressRequest request, CancellationToken ct);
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
    Shape = "Signed in by another provider: services.AddLeveeVerifiedAddresses<<YourMember>>(m => [m.<YourVerifiedEmail>]), the Host's record carrying only what the provider verified.",
    Index = "`AddLeveeVerifiedAddresses` in the Host, off Levee.Identity",
    Doc = "docs/security.md#Verified addresses")]
public static class VerifiedAddressesServiceCollectionExtensions
{
    /// <summary>
    /// The verified addresses an invitation is matched against, read from the caller as the Host made it: for an app whose
    /// people sign in with another provider, whose delegate puts on <typeparamref name="TPrincipal"/> only the addresses the
    /// provider verified (its <c>email</c> where <c>email_verified</c> is true). A caller of any other record has none. Read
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
    public Task<IReadOnlyList<string>> OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IReadOnlyList<string>>(request.Principal is TPrincipal caller
            ? [.. addresses(caller).OfType<string>().Where(a => !string.IsNullOrWhiteSpace(a))]
            : []);
    }
}

/// <summary>
/// An address as an invitation and a verified address are compared: an email trimmed and upper-cased (Identity's own
/// normalization), a phone number its leading <c>+</c> and digits. Null for neither.
/// </summary>
internal static class Addresses
{
    public static string? Canonical(string? address)
    {
        var trimmed = address?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }
        if (trimmed.Contains('@', StringComparison.Ordinal))
        {
            return trimmed.Length <= 254 && MailAddress.TryCreate(trimmed, out var mail) && mail.Address == trimmed
                && mail.Host.Length > 0 && !trimmed.Any(char.IsWhiteSpace)
                ? trimmed.ToUpperInvariant()
                : null;
        }
        var phone = string.Concat(trimmed.Where(c => c is not (' ' or '-' or '.' or '(' or ')')));
        return phone is ['+', .. var digits] && digits.Length is >= 8 and <= 15 && digits.All(char.IsAsciiDigit) ? phone : null;
    }
}

/// <summary>The calling person's verified addresses, canonical, from the registered provider: Levee's to ask, for them alone.</summary>
internal static class VerifiedAddresses
{
    public static async Task<string[]> OfAsync(IServiceProvider services, Principal person, string operation, CancellationToken ct)
    {
        var provider = services.GetService<IVerifiedAddresses>()
            ?? throw new InvalidOperationException(InvitationChecks.NoVerifiedAddresses.Format(operation));
        var addresses = await provider.OfAsync(new VerifiedAddressRequest(person), ct);
        return [.. addresses.Select(Addresses.Canonical).OfType<string>().Distinct(StringComparer.Ordinal)];
    }
}

/// <summary>
/// An invitation's delivery, held as the Host starts: the app's operation in the catalog and handled, internal and of no one's
/// scope, the address it's made with carried to it and kept out of the audit, and jobs to enqueue it with.
/// </summary>
internal sealed class InvitationDeliveryAtStart : IStartCheck
{
    public static InvitationDeliveryAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        List<string> problems = [];
        var roles = (services.GetService(typeof(LeveeOptions)) as LeveeOptions)?.Roles;
        foreach (var (delivery, declared) in new[] { (roles?.Delivery, "Invitations"), (roles?.ParentDelivery, "ParentInvitations") })
        {
            if (delivery is null)
            {
                continue;
            }
            var name = delivery.Operation.Name;
            var descriptor = (services.GetService(typeof(OperationCatalog)) as OperationCatalog)?.Find(delivery.Operation);
            var known = services.GetService(typeof(Microsoft.Extensions.DependencyInjection.IServiceProviderIsService)) as Microsoft.Extensions.DependencyInjection.IServiceProviderIsService;
            if (descriptor is null || (known is not null && !known.IsService(typeof(IOperationHandler<,>).MakeGenericType(delivery.Operation, typeof(Unit)))))
            {
                problems.Add(InvitationChecks.DeliveryUnknown.Format(name, declared));
            }
            else if (!descriptor.Internal || !descriptor.Unscoped || descriptor.Platform)
            {
                problems.Add(InvitationChecks.DeliveryMisdeclared.Format(name, declared));
            }
            else if (Unmarked(delivery, declared == "ParentInvitations" ? ScopeLevel.Parent : ScopeLevel.Partition) is { } why)
            {
                problems.Add(InvitationChecks.DeliveryUnmarked.Format(name, why, declared));
            }
            if (services.GetService(typeof(IPlatformJobs)) is null)
            {
                problems.Add(InvitationChecks.DeliveryWithoutJobs.Format("LeveeOptions.Membership", name));
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    /// <summary>Why the operation made for an invitation doesn't carry its address to the handler, or keeps it in the audit; null when it holds.</summary>
    internal static string? Unmarked(MembershipRoles.InvitationSender delivery, ScopeLevel level = ScopeLevel.Partition)
    {
        const string first = "first@example.test", second = "second@example.test";
        var made = delivery.Make(new InvitationDelivery(Guid.Empty, first, "partition", "role", DateTimeOffset.UnixEpoch, "inviter") { Level = level });
        if (made.GetType() != delivery.Operation)
        {
            return $"is made as {made.GetType().Name}, not the declared {delivery.Operation.Name}";
        }
        if (!System.Text.Json.JsonSerializer.Serialize(made, delivery.Operation, LeveeJson.Options).Contains(first, StringComparison.Ordinal))
        {
            return "is made without the invitation's address, so it would be sent to no one";
        }
        var other = delivery.Make(new InvitationDelivery(Guid.Empty, second, "partition", "role", DateTimeOffset.UnixEpoch, "inviter") { Level = level });
        var redacted = LeveeJson.Redact(made, delivery.Operation);
        return redacted.Contains(first, StringComparison.Ordinal) || redacted != LeveeJson.Redact(other, delivery.Operation)
            ? "keeps the address in a member the audit records whole"
            : null;
    }
}

internal static class InvitationChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck DeliveryUnknown = new(Area,
        "{0}, named by LeveeOptions.Membership's {1}, isn't an operation of the catalog with a handler, so no invitation is delivered. "
        + "Fix: declare it in Contracts, [Operation(\"<your.name>\", \"<your-access>\", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)], and its handler in Application.");

    public static readonly RunTimeCheck InvitationByJoin = new(Area,
        "{0} joins its caller by an invitation (Joins = Join.Invited) and asked IInvitations to {1}: the accepting write joins and does nothing else. "
        + "Fix: {1} from a member's own write, whose role there grants it.");

    public static readonly StartupCheck DeliveryMisdeclared = new(Area,
        "{0}, named by LeveeOptions.Membership's {1}, isn't declared as an invitation's delivery is sent. "
        + "Fix: declare it Internal = true, Unscoped = true, and grant its access in the access policy to the platform's sender, "
        + "(\"<your-access>\", {{ Subject: InvitationSender.Subject, Kind: SubjectKind.System }}) => null.");

    public static readonly StartupCheck DeliveryUnmarked = new(Area,
        "{0}, named by LeveeOptions.Membership's {2}, {1}. "
        + "Fix: carry the address in one member marked personal, public sealed record {0}([property: Personal] string To, string Partition, string Role, DateTimeOffset Expires), made from invite.Address.");

    public static readonly StartupCheck DeliveryWithoutJobs = new(Area,
        "{0} declares {1} to deliver each invitation, and no jobs are registered to enqueue it with the invitation. "
        + "Fix: add Levee's jobs, builder.Services.AddLeveeOxbow(<YourJobsDataSource>).AddLeveeJobs(), or take Invitations(...) out and let invitees find theirs (IInvitations.MineAsync).");

    public static readonly RunTimeCheck InvitationOutsideHandler = new(Area,
        "IInvitations was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: invite in the handler of the partition's write, awaited before it returns.");

    public static readonly RunTimeCheck InvitationOutsidePartition = new(Area,
        "{0} asked IInvitations to {1} {2}: an invitation is a partition's or, at its level, a parent's. Fix: {3}.");

    public static readonly RunTimeCheck InvitationNotThePersons = new(Area,
        "{0} asked IInvitations to {1} as {2}{3}: a person's own invitations are read and declined by them, before they're in the partition. "
        + "Fix: send it as the member the Host made from the token (LeveeSignIn.Principal), from an operation declared [Operation(..., Unscoped = true{4})].");

    public static readonly RunTimeCheck InvitationsCached = new(Area,
        "{0} asked IInvitations for {1} from a [Cached] read, and an invitation expires with no write, so a kept answer would outlive it. "
        + "Fix: take [Cached] off the read.");

    public static readonly RunTimeCheck InvitedRoleUndeclared = new(Area,
        "{0} invited as the role '{1}', which LeveeOptions.Membership doesn't declare, so accepting it would grant nothing. "
        + "Fix: invite as one of the declared roles ({2}).");

    public static readonly RunTimeCheck InvitedUntilPast = new(Area,
        "{0} invited until {1}, which isn't after the operation's time, so no one could accept it. "
        + "Fix: invite until a time ahead, context.Now.AddDays(<YourDays>).");

    public static readonly RunTimeCheck NoVerifiedAddresses = new(Area,
        "{0} needs the calling person's verified addresses, and no IVerifiedAddresses is registered. "
        + "Fix: sign people in with Levee.Identity (AddLeveeIdentity registers it), or read them from the caller the Host makes from another provider's token, "
        + "services.AddLeveeVerifiedAddresses<<YourMember>>(m => [m.<YourVerifiedEmail>]), its record carrying only addresses the provider verified.");
}
