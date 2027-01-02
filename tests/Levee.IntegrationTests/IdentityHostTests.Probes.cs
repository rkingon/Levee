// The words the third-party Host's resources offer, each in the line its consent page shows.
[assembly: Levee.AccessWord("integration", "Read and touch the tenant's integration probes.")]
[assembly: Levee.AccessWord("keys", "Issue the tenant's keys and hand its clients over.")]
[assembly: Levee.AccessWord("member.read", "Read the tenant's members.")]
[assembly: Levee.AccessWord("ops.read", "Look at the platform's operations probe.")]
[assembly: Levee.AccessWord("ops.write", "Change the platform's operations probe.")]

namespace Levee.IntegrationTests;

public sealed record WhoIs(string Kind, string Subject, string? Scope, string? Session = null, SubjectKind As = SubjectKind.User, string? Holder = null);

/// <summary>Who the Host made the caller, from what anyone signed in may ask.</summary>
[Operation("identity.whoami", "signed-in", Unscoped = true)]
public sealed record WhoAmI : IOperation<WhoIs>;

internal sealed class WhoAmIHandler : IOperationHandler<WhoAmI, WhoIs>
{
    public Task<Result<WhoIs>> HandleAsync(WhoAmI operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<WhoIs>>(new WhoIs(context.Principal.GetType().Name, context.Principal.Subject, (context.Principal as IScopedPrincipal)?.ScopeKey,
            context.Principal switch { Person p => p.SessionId, StaffMember s => s.SessionId, Visitor v => v.SessionId, _ => null }, context.Principal.Kind,
            (context.Principal as IHeldPrincipal)?.Holder));
}

/// <summary>A tenant's read in one scope key: a client's own, and nobody else's.</summary>
[Operation("identity.tenant_read", "integration")]
public sealed record TenantRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class TenantReadHandler : IOperationHandler<TenantRead, string>
{
    public Task<Result<string>> HandleAsync(TenantRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key!);
}

/// <summary>
/// A client only in the scope key it was registered for, whole (its mode too); anyone signed in may ask who they are; a
/// member's notes as membership holds them.
/// </summary>
[Refuses("access.denied")]
internal sealed class IdentityAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            // The platform naming an organization, for an account's ending to race.
            ("account-close-platform", SystemPrincipal) when request.Scope.Platform => null,
            ("signed-in", Person or Integration or Backoffice or Visitor or StaffMember) when request.Scope.Unscoped => null,
            ("sign-in", SystemPrincipal { Subject: "levee.identity" } or ParentClientAdmitter or ParentNamer) => null,
            // The database holds an organization's client to the projects under it, and Levee to its own words.
            ("integration" or "signed-in" or "anywhere", OrgIntegration) => null,
            ("partition-names", SystemPrincipal { Subject: "levee.identity" }) => null,
            ("staff-admin", SystemPrincipal { Subject: "platform-admin" } or Backoffice) when request.Scope.Platform => null,
            ("platform-credentials", StaffMember or StaffSignedIn or Backoffice) when request.Scope.Platform => null,
            ("levee.credentials.read" or "levee.credentials.write", StaffMember or Backoffice or StaffConnection) when request.Scope.Platform => null,
            // As broad as a policy gets: the dispatcher still holds a guest to its own partition.
            ("guest", Visitor or JobPrincipal) => null,
            // A guest's notes, in its own partition alone, as the dispatcher holds it.
            ("member", Visitor) => null,
            ("integration" or "keys", Integration client) when request.Scope.Key == client.ScopeKey => null,
            // Whatever the scope: what holds a credential's caller to its own scope key is then Levee's alone.
            ("anywhere", Integration or Backoffice) => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            (_, Person) => null,
            // A member's own reach, which the dispatcher narrows to the partition and the words they consented to.
            (_, Connector or MappedConnector or OrgConnector) => null,
            // Staff's own work, whether they send it or a client they connected does, which Levee narrows to the words they selected.
            ("ops.read" or "ops.write", StaffMember or StaffConnection) when request.Scope.Platform => null,
            // Levee's own staff operations, as its staff gate granted them.
            _ when request.ModuleGranted => null,
            _ => Error.Forbidden("access.denied", "No."),
        });

    // Every caller is listed everything it may be granted; a credential is narrowed by Levee to its own words.
    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>What anyone may ask, with no sign-in at all.</summary>
[Operation("identity.ping", "anyone", Unscoped = true)]
public sealed record AnonymousPing : IOperation<string>;

internal sealed class AnonymousPingHandler : IOperationHandler<AnonymousPing, string>
{
    public Task<Result<string>> HandleAsync(AnonymousPing operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Principal.Kind.ToString());
}

/// <summary>An app with no sign-in: anyone, in no one's scope, and nothing else.</summary>
[Refuses("access.denied")]
internal sealed class AnonymousAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request is { Operation.Access: "anyone", Scope: { Unscoped: true, Key: null } } ? null : Error.Forbidden("access.denied", "No."));
}

/// <summary>A key issued in a scope, limited to the access words asked for, answered once.</summary>
[Operation("identity.keys_issue", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueProbeKey(Guid Id, string Scope, IReadOnlyList<string> Access, DateTimeOffset? Expires = null) : IOperation<IssuedProbeKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

public sealed record IssuedProbeKey(Guid Id, string Prefix, [property: Secret] string Key);

internal sealed class IssueProbeKeyHandler(IApiKeys keys) : IOperationHandler<IssueProbeKey, IssuedProbeKey>
{
    public async Task<Result<IssuedProbeKey>> HandleAsync(IssueProbeKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueAsync(operation.Id, operation.Access, operation.Expires, ct);
        return issued.IsSuccess ? new IssuedProbeKey(issued.Value.Id, issued.Value.Prefix, issued.Value.Key) : issued.Error;
    }
}

[Operation("identity.keys_revoke", "keys", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeProbeKey(Guid Id, string Scope) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class RevokeProbeKeyHandler(IApiKeys keys) : IOperationHandler<RevokeProbeKey, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeProbeKey operation, OperationContext context, CancellationToken ct) =>
        await keys.RevokeAsync(operation.Id, ct);
}

public sealed record ProbeKey(Guid Id, string Prefix, IReadOnlyList<string> Access, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt, string? Holder = null);

[Operation("identity.keys_list", "keys")]
public sealed record ListProbeKeys(string Scope) : IOperation<IReadOnlyList<ProbeKey>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListProbeKeysHandler(IApiKeys keys) : IOperationHandler<ListProbeKeys, IReadOnlyList<ProbeKey>>
{
    public async Task<Result<IReadOnlyList<ProbeKey>>> HandleAsync(ListProbeKeys operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProbeKey>>.Success([.. (await keys.ListAsync(ct)).Select(k => new ProbeKey(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt, k.Holder))]);
}

/// <summary>A read the policy grants a credential in any scope: Levee alone holds it to its own.</summary>
[Operation("identity.any_read", "anywhere")]
public sealed record AnyRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class AnyReadHandler : IOperationHandler<AnyRead, string>
{
    public Task<Result<string>> HandleAsync(AnyRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key!);
}
/// <summary>A guest the provider started: held to its own partition, its subject.</summary>
[SignedIn(Caller.Guest)]
public sealed record Visitor(string Subject, string ScopeKey, string SessionId) : Principal(Subject), IGuestPrincipal;

/// <summary>What the probes' senders were handed: each address's codes, in the order sent, and each promotion sent.</summary>
internal static class Outbox
{
    /// <summary>Guests whose promotion's handler, once it's entered, waits until it's released.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Gate> Gated = new();

    /// <summary>Guests whose promotion fails the first time it's sent.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<string>> Codes = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Promotions = new();

    /// <summary>Members a guest's move is refused for, whatever guest.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> RefusingMembers = new();

    /// <summary>A write a guest's handler sent and didn't wait for, each guest's latest.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> Unawaited = new();

    /// <summary>The notes each guest's move took, as a promotion that moves the records present when it runs read them.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<Guid>> MovedNotes = new();

    /// <summary>Guests whose promotion the app's handler refuses, for as long as they're here.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> RefusingWork = new();

    /// <summary>Guests whose promotion an admission refuses before its key is read, for as long as they're here.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> NotAdmitting = new();

    /// <summary>What each address's send does as it's handed the code, before it answers (a vendor taking its time).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Action> Sending = new();

    /// <summary>Addresses whose send the vendor refuses.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Refusing = new();

    public sealed record Gate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public static string Last(string address) => Codes.TryGetValue(address, out var sent) && sent.LastOrDefault() is { } code ? code : "";
}

[Operation("identity.send_email_code", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.refused"])]
public sealed record SendEmailCode(string To, [property: Secret] string Code) : IOperation<Unit>;

internal sealed class SendEmailCodeHandler : IOperationHandler<SendEmailCode, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendEmailCode operation, OperationContext context, CancellationToken ct)
    {
        if (Outbox.Refusing.ContainsKey(operation.To))
        {
            return Task.FromResult<Result<Unit>>(Error.Unavailable("probe.refused", "The vendor refused it."));
        }
        if (Outbox.Sending.TryGetValue(operation.To, out var sending))
        {
            sending();
        }
        Outbox.Codes.GetOrAdd(operation.To, _ => new()).Enqueue(operation.Code);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("identity.send_text_code", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendTextCode(string To, [property: Secret] string Code) : IOperation<Unit>;

internal sealed class SendTextCodeHandler : IOperationHandler<SendTextCode, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendTextCode operation, OperationContext context, CancellationToken ct)
    {
        Outbox.Codes.GetOrAdd(operation.To, _ => new()).Enqueue(operation.Code);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A sender that writes the code where the audit keeps it whole: refused as the Host starts.</summary>
[Operation("identity.send_code_openly", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendCodeOpenly(string To, [property: Secret] string Code, string Body) : IOperation<Unit>;

internal sealed class SendCodeOpenlyHandler : IOperationHandler<SendCodeOpenly, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendCodeOpenly operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A guest's work kept: the member made its partition's owner, in the same write.</summary>
[Operation("identity.keep_guest_work", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.work_refused"])]
public sealed record KeepGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        if (Outbox.Gated.TryGetValue(operation.Partition, out var gate))
        {
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(ct);
        }
        if (Outbox.FailingOnce.TryRemove(operation.Partition, out _))
        {
            throw new InvalidOperationException("The guest's work couldn't be kept this once.");
        }
        if (Outbox.RefusingWork.ContainsKey(operation.Partition))
        {
            return Error.Forbidden("probe.work_refused", "The app keeps none of this guest's work.");
        }
        await memberships.GrantAsync(operation.Member, ["owner"], ct);
        Outbox.Promotions.AddOrUpdate($"{operation.Partition}->{operation.Member}", 1, (_, n) => n + 1);
        return Unit.Value;
    }
}

/// <summary>A guest's work kept by a vendor as well, which a refusal after it can't take back.</summary>
[Operation("identity.keep_guest_work_outside", "sign-in", Internal = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.work_refused"])]
public sealed record KeepGuestWorkOutside(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class KeepGuestWorkOutsideHandler : IOperationHandler<KeepGuestWorkOutside, Unit>
{
    public Task<Result<Unit>> HandleAsync(KeepGuestWorkOutside operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Outbox.RefusingWork.ContainsKey(operation.Partition)
            ? Error.Forbidden("probe.work_refused", "The vendor was told, and then the app kept none of this guest's work.")
            : Unit.Value);
}

/// <summary>Refuses a guest's promotion before its key is read, as an admission reading what a first send made may.</summary>
[Refuses("probe.work_refused")]
internal sealed class AdmitsNoGuestWork : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(operation is KeepGuestWork { Partition: var guest } && Outbox.NotAdmitting.ContainsKey(guest)
            ? Error.Forbidden("probe.work_refused", "The app admits none of this guest's work now.")
            : null);
}

/// <summary>A guest's write in a partition the input names: refused anywhere but its own, whatever the policy grants.</summary>
[Operation("identity.guest_write", "guest", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GuestWrite(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class GuestWriteHandler : IOperationHandler<GuestWrite, string>
{
    public Task<Result<string>> HandleAsync(GuestWrite operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key!);
}

/// <summary>A misuse of <see cref="IApiKeys"/>, answered with the refusal it threw, so a test reads exactly which.</summary>
internal static class Misuse
{
    public static async Task<Result<string>> RefusalAsync(Func<Task> misuse)
    {
        try
        {
            await misuse();
            return "allowed";
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }
    }
}

/// <summary>A scope's write that issues a key, or a client, of a kind the app may declare no lead for.</summary>
[Operation("identity.credential_issue_undeclared", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueUndeclaredCredential(string Scope, bool Key) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueUndeclaredCredentialHandler(IApiKeys keys, IRegisteredClients clients) : IOperationHandler<IssueUndeclaredCredential, string>
{
    public Task<Result<string>> HandleAsync(IssueUndeclaredCredential operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => operation.Key
            ? keys.IssueAsync(Guid.CreateVersion7(), ["integration"], null, ct)
            : clients.IssueAsync(Guid.CreateVersion7(), ["integration"], ct));
}

/// <summary>A scope's read that tries to issue a key, which commits nothing.</summary>
[Operation("identity.keys_issue_from_read", "keys")]
public sealed record IssueKeyFromRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueKeyFromReadHandler(IApiKeys keys) : IOperationHandler<IssueKeyFromRead, string>
{
    public Task<Result<string>> HandleAsync(IssueKeyFromRead operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => keys.IssueAsync(Guid.CreateVersion7(), ["keys"], null, ct));
}

/// <summary>A scope's operation declaring only a vendor's effect that tries to issue a key: writable, and declaring no write.</summary>
[Operation("identity.keys_issue_outside", "keys", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record IssueKeyOutside(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueKeyOutsideHandler(IApiKeys keys) : IOperationHandler<IssueKeyOutside, string>
{
    public Task<Result<string>> HandleAsync(IssueKeyOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => keys.IssueAsync(Guid.CreateVersion7(), ["keys"], null, ct));
}

/// <summary>A write in no scope that tries to issue a key, which is a scope's.</summary>
[Operation("identity.keys_issue_unscoped", "keys", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueKeyUnscoped : IOperation<string>;

internal sealed class IssueKeyUnscopedHandler(IApiKeys keys) : IOperationHandler<IssueKeyUnscoped, string>
{
    public Task<Result<string>> HandleAsync(IssueKeyUnscoped operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => keys.IssueAsync(Guid.CreateVersion7(), ["keys"], null, ct));
}

/// <summary>A [Cached] read that lists the scope's keys, whose last use no write's generation covers.</summary>
[Operation("identity.keys_list_cached", "keys")]
[Cached(Seconds = 60)]
public sealed record ListKeysCached(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListKeysCachedHandler(IApiKeys keys) : IOperationHandler<ListKeysCached, string>
{
    public Task<Result<string>> HandleAsync(ListKeysCached operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => keys.ListAsync(ct));
}

/// <summary>Accepting an invitation to a partition: the person joins as it opens, and is told the role they hold there.</summary>
[Operation("identity.join_invited", "member.join", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record JoinInvited(string Partition) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

/// <summary>What a partition is called, for the consent page: blank for one the app has no name for, refused for one it can't read.</summary>
[Operation("identity.partition_name", "partition-names", Internal = true, Errors = ["partition.unreadable"])]
public sealed record NamePartition(string Partition) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class JoinInvitedHandler : IOperationHandler<JoinInvited, string>
{
    public Task<Result<string>> HandleAsync(JoinInvited operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(RoleText.Of(context.Roles) ?? "");
}

/// <summary>
/// Who the probes' app counts as staff (its own table, as an app keeps one), each decision it was asked, and subjects whose
/// decision fails to answer once.
/// </summary>
internal static class Staffing
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Staff = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    /// <summary>Clients the app refuses everyone, whoever they are.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> RefusedClients = new();

    /// <summary>Clients whose decision fails to answer once, whoever signs in.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingClients = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<DecideSignIn>> Asked = new();

    /// <summary>Subjects whose next decision, once it's entered, waits until it's released, and is then answered as things are.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Outbox.Gate> Held = new();
}

/// <summary>
/// Who signs into which web: Admin (<c>admin</c>) only staff, the Console (<c>web</c>) and the native app (<c>app</c>) only
/// members and guests, a staff tool (<c>staff-cli-*</c>) only staff, any other client whoever signs in, as what they are.
/// </summary>
[Operation("identity.decide_sign_in", "sign-in", Internal = true, Unscoped = true, Errors = ["probe.unavailable"])]
public sealed record DecideSignIn(string Subject, string Client, string Method, string? Provider, [property: Personal] string? Domain, bool ThirdParty = false,
    string? Session = null, IReadOnlyList<string>? Standing = null, bool Granted = false, bool FirstParty = false)
    : IOperation<SignInAs>;

internal sealed class DecideSignInHandler : IOperationHandler<DecideSignIn, SignInAs>
{
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct)
    {
        Staffing.Asked.GetOrAdd(operation.Subject, _ => new()).Enqueue(operation);
        if (Staffing.Held.TryRemove(operation.Subject, out var gate))
        {
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(ct);
        }
        if (Staffing.FailingOnce.TryRemove(operation.Subject, out _) || Staffing.FailingClients.TryRemove(operation.Client, out _))
        {
            return Error.Unavailable("probe.unavailable", "The staff table couldn't be read.");
        }
        var staff = Staffing.Staff.ContainsKey(operation.Subject);
        return (operation.Client, operation.Method) switch
        {
            _ when Staffing.RefusedClients.ContainsKey(operation.Client) => SignInAs.Refused,
            (_, "guest") => operation.Client is "web" or "app" or "funnel" or "members" or "first" ? SignInAs.Guest : SignInAs.Refused,
            ("admin", _) => staff || operation.Granted ? SignInAs.Staff : SignInAs.Refused,
            // Only a member, or someone invited to be one, so the invitation can be accepted.
            ("members", _) => operation.Standing is { Count: > 0 } ? SignInAs.Person : SignInAs.Refused,
            ("web", _) => staff ? SignInAs.Refused : SignInAs.Person,
            ({ } client, _) when client.StartsWith("staff-cli", StringComparison.Ordinal) => staff ? SignInAs.Staff : SignInAs.Refused,
            // A client someone connects: staff under the platform's grant connect as staff, everyone else as a member.
            _ when operation.ThirdParty && operation.Granted => SignInAs.Staff,
            _ => staff ? SignInAs.Staff : SignInAs.Person,
        };
    }
}

internal sealed class NamePartitionHandler : IOperationHandler<NamePartition, string>
{
    /// <summary>Each partition a name was asked in, so a test sees none was asked where it shouldn't be.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentBag<string> Asked = [];

    public Task<Result<string>> HandleAsync(NamePartition operation, OperationContext context, CancellationToken ct)
    {
        Asked.Add(context.Scope.Key!);
        return Task.FromResult<Result<string>>(operation.Partition switch
        {
            "acme" => "Acme Corporation",
            "broken" => Error.Conflict("partition.unreadable", "Its name can't be read."),
            _ => "  ",
        });
    }
}

/// <summary>A decision that writes, which sign-in refuses as the Host starts.</summary>
[Operation("identity.decide_by_writing", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DecideByWriting(string Subject) : IOperation<SignInAs>;

internal sealed class DecideByWritingHandler : IOperationHandler<DecideByWriting, SignInAs>
{
    public Task<Result<SignInAs>> HandleAsync(DecideByWriting operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SignInAs>>(SignInAs.Person);
}

/// <summary>A staff caller asking for its own memberships, which it has none of.</summary>
[Operation("identity.my_memberships", "signed-in", Unscoped = true)]
public sealed record SignedInMemberships : IOperation<int>;

internal sealed class SignedInMembershipsHandler(IMemberships memberships) : IOperationHandler<SignedInMemberships, int>
{
    public async Task<Result<int>> HandleAsync(SignedInMemberships operation, OperationContext context, CancellationToken ct) =>
        (await memberships.MineAsync(ct)).Count;
}

/// <summary>A third-party client acting for a member: the partition and the words the member consented to, and the client.</summary>
[SignedIn(Caller.Delegate)]
public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

/// <summary>A delegate a Host's own mapping makes, unmarked: the start doesn't refuse a Host whose mapping it can't see.</summary>
public sealed record MappedConnector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

/// <summary>What staff look at, and who's looking: the client a connection acts through among it.</summary>
[Operation("identity.ops_look", "ops.read", Platform = true)]
public sealed record OpsLook : IOperation<OpsSeen>;

public sealed record OpsSeen(string Kind, string Subject, SubjectKind Recorded, bool Staff);

internal sealed class OpsLookHandler : IOperationHandler<OpsLook, OpsSeen>
{
    // Staff as a module's staff-only operation's gate judges them.
    public Task<Result<OpsSeen>> HandleAsync(OpsLook operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<OpsSeen>>(new OpsSeen(context.Principal.GetType().Name, context.Principal.Subject, context.Principal.Kind, StaffCallers.Are(context.Principal)));
}

/// <summary>What staff watch: one thing said, then open until its credential ends it.</summary>
[Operation("identity.ops_watch", "ops.read", Platform = true)]
public sealed record OpsWatch : ISubscription<int>;

internal sealed class OpsWatchHandler : ISubscriptionHandler<OpsWatch, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(OpsWatch subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return 1;
        await Task.Delay(Timeout.Infinite, ct);
    }
}

/// <summary>Staff's consents, asked from a client they connected: a connection manages none.</summary>
[Operation("identity.ops_consents", "ops.read", Platform = true)]
public sealed record OpsConsents : IOperation<int>;

internal sealed class OpsConsentsHandler(IConsents consents) : IOperationHandler<OpsConsents, int>
{
    public async Task<Result<int>> HandleAsync(OpsConsents operation, OperationContext context, CancellationToken ct) => (await consents.MineAsync(ct)).Count;
}

/// <summary>What staff change, audited as whoever sent it.</summary>
[Operation("identity.ops_change", "ops.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record OpsChange(string Note) : IOperation<Unit>;

internal sealed class OpsChangeHandler : IOperationHandler<OpsChange, Unit>
{
    /// <summary>Notes whose call waits here, its standing held, until the test lets it go: entered, then released.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (TaskCompletionSource Entered, Task Released)> Held = new();

    public async Task<Result<Unit>> HandleAsync(OpsChange operation, OperationContext context, CancellationToken ct)
    {
        if (Held.TryGetValue(operation.Note, out var gate))
        {
            gate.Entered.TrySetResult();
            await gate.Released;
        }
        return Unit.Value;
    }
}

/// <summary>What staff undo for good: each call approved by a person before it runs; one that fails leaves its approval for its retry.</summary>
[Operation("identity.ops_forget", "ops.write", Summary = "Forgets a probe's line for good.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Destructive = true, Errors = ["probe.failed"])]
public sealed record OpsForget(string Note, double Weight = 0) : IOperation<Unit>;

internal sealed class OpsForgetHandler : IOperationHandler<OpsForget, Unit>
{
    /// <summary>Notes whose next call fails once, after its approval was spent.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Ran = new();

    public Task<Result<Unit>> HandleAsync(OpsForget operation, OperationContext context, CancellationToken ct)
    {
        if (FailingOnce.TryRemove(operation.Note, out _))
        {
            return Task.FromResult<Result<Unit>>(Error.Unavailable("probe.failed", "It failed this once."));
        }
        Ran.Enqueue(operation.Note);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Staff's own grant, revoked by a call this one's handler sends as the platform: the sent call's answer, its code where refused.</summary>
[Operation("identity.ops_drop_grant", "ops.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record OpsDropGrant(Guid Grant) : IOperation<string>;

internal sealed class OpsDropGrantHandler(Dispatcher dispatcher) : IOperationHandler<OpsDropGrant, string>
{
    public async Task<Result<string>> HandleAsync(OpsDropGrant operation, OperationContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new RevokeStaff(operation.Grant), new SystemPrincipal("platform-admin"), ct) is var sent && sent.IsSuccess
            ? $"revoked:{sent.Value}" : sent.Error.Code;
}

/// <summary>Staff's own consent, revoked by a call this one's handler sends as the person: the sent call's answer, its code where refused.</summary>
[Operation("identity.ops_drop_consent", "ops.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record OpsDropConsent(Guid Consent) : IOperation<string>;

internal sealed class OpsDropConsentHandler(Dispatcher dispatcher) : IOperationHandler<OpsDropConsent, string>
{
    public async Task<Result<string>> HandleAsync(OpsDropConsent operation, OperationContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new RevokeConsent(operation.Consent), new Person(context.Principal.Subject), ct) is var sent && sent.IsSuccess
            ? $"revoked:{sent.Value}" : sent.Error.Code;
}

/// <summary>A tenant's write, audited as whoever sent it.</summary>
[Operation("identity.touch", "integration", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record Touch(string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class TouchHandler : IOperationHandler<Touch, Unit>
{
    public Task<Result<Unit>> HandleAsync(Touch operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public sealed record ConsentSeen(Guid Id, string Client, string Scope, IReadOnlyList<string> Access);

/// <summary>The person's own consents.</summary>
[Operation("identity.consents_mine", "signed-in", Unscoped = true)]
public sealed record MyConsents : IOperation<IReadOnlyList<ConsentSeen>>;

internal sealed class MyConsentsHandler(IConsents consents) : IOperationHandler<MyConsents, IReadOnlyList<ConsentSeen>>
{
    public async Task<Result<IReadOnlyList<ConsentSeen>>> HandleAsync(MyConsents operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ConsentSeen>>.Success([.. (await consents.MineAsync(ct)).Select(c => new ConsentSeen(c.Id, c.Client, c.Scope, c.Access))]);
}

[Operation("identity.consents_revoke", "signed-in", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeConsent(Guid Id) : IOperation<bool>;

internal sealed class RevokeConsentHandler(IConsents consents) : IOperationHandler<RevokeConsent, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeConsent operation, OperationContext context, CancellationToken ct) =>
        await consents.RevokeAsync(operation.Id, ct);
}

/// <summary>A read that tries to revoke: refused, since a read commits nothing.</summary>
[Operation("identity.consents_revoke_in_read", "signed-in", Unscoped = true)]
public sealed record RevokeConsentInRead(Guid Id) : IOperation<bool>;

internal sealed class RevokeConsentInReadHandler(IConsents consents) : IOperationHandler<RevokeConsentInRead, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeConsentInRead operation, OperationContext context, CancellationToken ct) =>
        await consents.RevokeAsync(operation.Id, ct);
}

/// <summary>The person's own operation declaring only a vendor's effect that tries to revoke: writable, and declaring no write.</summary>
[Operation("identity.consents_revoke_outside", "signed-in", Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeConsentOutside(Guid Id) : IOperation<string>;

internal sealed class RevokeConsentOutsideHandler(IConsents consents) : IOperationHandler<RevokeConsentOutside, string>
{
    public Task<Result<string>> HandleAsync(RevokeConsentOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => consents.RevokeAsync(operation.Id, ct));
}

/// <summary>Each session the app was told signed out, and sessions whose telling fails once.</summary>
internal static class SignedOut
{
    public static readonly System.Collections.Concurrent.ConcurrentQueue<(string Subject, string Session)> Told = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();
}

/// <summary>What the app keeps per session, ended as its person signs out.</summary>
[Operation("identity.forget_session", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.unavailable"])]
public sealed record ForgetSession(string Subject, string Session) : IOperation<Unit>;

internal sealed class ForgetSessionHandler : IOperationHandler<ForgetSession, Unit>
{
    public Task<Result<Unit>> HandleAsync(ForgetSession operation, OperationContext context, CancellationToken ct)
    {
        if (SignedOut.FailingOnce.TryRemove(operation.Session, out _))
        {
            return Task.FromResult<Result<Unit>>(Error.Unavailable("probe.unavailable", "The session store couldn't be reached."));
        }
        SignedOut.Told.Enqueue((operation.Subject, operation.Session));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A sign-out's operation declared as a read, which sign-in refuses to send.</summary>
[Operation("identity.read_session", "sign-in", Internal = true, Unscoped = true)]
public sealed record ReadSession(string Session) : IOperation<Unit>;

internal sealed class ReadSessionHandler : IOperationHandler<ReadSession, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReadSession operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A signed-in caller's stream that says one thing and stays open: only its credential ends it.</summary>
[Operation("identity.watch_signed_in", "signed-in", Unscoped = true)]
public sealed record WatchSignedIn : ISubscription<int>;

internal sealed class WatchSignedInHandler : ISubscriptionHandler<WatchSignedIn, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchSignedIn subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return 1;
        await Task.Delay(Timeout.Infinite, ct);
    }
}
