namespace Levee.IntegrationTests;

public sealed record WhoIs(string Kind, string Subject, string? Scope, string? Session = null, SubjectKind As = SubjectKind.User);

/// <summary>Who the Host made the caller, from what anyone signed in may ask.</summary>
[Operation("identity.whoami", "signed-in", Unscoped = true)]
public sealed record WhoAmI : IOperation<WhoIs>;

internal sealed class WhoAmIHandler : IOperationHandler<WhoAmI, WhoIs>
{
    public Task<Result<WhoIs>> HandleAsync(WhoAmI operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<WhoIs>>(new WhoIs(context.Principal.GetType().Name, context.Principal.Subject, (context.Principal as IScopedPrincipal)?.ScopeKey,
            context.Principal switch { Person p => p.SessionId, StaffMember s => s.SessionId, _ => null }, context.Principal.Kind));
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
            ("signed-in", Person or Integration or Backoffice or Visitor or StaffMember) when request.Scope.Unscoped => null,
            ("sign-in", SystemPrincipal { Subject: "levee.identity" }) => null,
            // As broad as a policy gets: the dispatcher still holds a guest to its own partition.
            ("guest", Visitor or JobPrincipal) => null,
            ("integration" or "keys", Integration client) when request.Scope.Key == client.ScopeKey => null,
            // Whatever the scope: what holds a credential's caller to its own scope key is then Levee's alone.
            ("anywhere", Integration or Backoffice) => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            (_, Person) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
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

public sealed record ProbeKey(Guid Id, string Prefix, IReadOnlyList<string> Access, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

[Operation("identity.keys_list", "keys")]
public sealed record ListProbeKeys(string Scope) : IOperation<IReadOnlyList<ProbeKey>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListProbeKeysHandler(IApiKeys keys) : IOperationHandler<ListProbeKeys, IReadOnlyList<ProbeKey>>
{
    public async Task<Result<IReadOnlyList<ProbeKey>>> HandleAsync(ListProbeKeys operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProbeKey>>.Success([.. (await keys.ListAsync(ct)).Select(k => new ProbeKey(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt))]);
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
public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

/// <summary>What the probes' senders were handed: each address's codes, in the order sent, and each promotion sent.</summary>
internal static class Outbox
{
    /// <summary>Guests whose promotion fails the first time it's sent.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<string>> Codes = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Promotions = new();

    /// <summary>Addresses whose send the vendor refuses.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Refusing = new();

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
[Operation("identity.keep_guest_work", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        if (Outbox.FailingOnce.TryRemove(operation.Partition, out _))
        {
            throw new InvalidOperationException("The guest's work couldn't be kept this once.");
        }
        await memberships.GrantAsync(operation.Member, "owner", ct);
        Outbox.Promotions.AddOrUpdate($"{operation.Partition}->{operation.Member}", 1, (_, n) => n + 1);
        return Unit.Value;
    }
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

internal sealed class JoinInvitedHandler : IOperationHandler<JoinInvited, string>
{
    public Task<Result<string>> HandleAsync(JoinInvited operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Role ?? "");
}

/// <summary>
/// Who the probes' app counts as staff (its own table, as an app keeps one), each decision it was asked, and subjects whose
/// decision fails to answer once.
/// </summary>
internal static class Staffing
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Staff = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<DecideSignIn>> Asked = new();
}

/// <summary>
/// Who signs into which web: Admin (<c>admin</c>) only staff, the Console (<c>web</c>) only members and guests, a staff tool
/// (<c>staff-cli-*</c>) only staff, any other device whoever signs in, as what they are.
/// </summary>
[Operation("identity.decide_sign_in", "sign-in", Internal = true, Unscoped = true, Errors = ["probe.unavailable"])]
public sealed record DecideSignIn(string Subject, string Client, string Method, string? Provider, [property: Personal] string? Domain) : IOperation<SignInAs>;

internal sealed class DecideSignInHandler : IOperationHandler<DecideSignIn, SignInAs>
{
    public Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct)
    {
        Staffing.Asked.GetOrAdd(operation.Subject, _ => new()).Enqueue(operation);
        if (Staffing.FailingOnce.TryRemove(operation.Subject, out _))
        {
            return Task.FromResult<Result<SignInAs>>(Error.Unavailable("probe.unavailable", "The staff table couldn't be read."));
        }
        var staff = Staffing.Staff.ContainsKey(operation.Subject);
        return Task.FromResult<Result<SignInAs>>((operation.Client, operation.Method) switch
        {
            (_, "guest") => operation.Client == "web" ? SignInAs.Guest : SignInAs.Refused,
            ("admin", _) => staff ? SignInAs.Staff : SignInAs.Refused,
            ("web", _) => staff ? SignInAs.Refused : SignInAs.Person,
            ({ } client, _) when client.StartsWith("staff-cli", StringComparison.Ordinal) => staff ? SignInAs.Staff : SignInAs.Refused,
            _ => staff ? SignInAs.Staff : SignInAs.Person,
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
