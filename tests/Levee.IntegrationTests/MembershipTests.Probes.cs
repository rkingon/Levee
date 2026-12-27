using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>
/// A person signed in through the provider: who they are, the sign-in they came from, and nothing of where they belong. The
/// session is optional where a test makes one directly.
/// </summary>
[SignedIn(Caller.Person)]
public sealed record Person(string Subject, string? SessionId = null) : Principal(Subject), IMemberPrincipal;

/// <summary>The platform's own staff, signed in as people are where the app's decision says so.</summary>
[SignedIn(Caller.Staff)]
public sealed record StaffMember(string Subject, string SessionId) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>A third-party client the platform's staff connected: their words, and the client acting.</summary>
[SignedIn(Caller.StaffDelegate)]
public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>
/// A tenant's server, its client registered for one scope key (one mode of one tenant), or a key issued for one of its holders (a
/// source, an agent), held to that holder there; none for the scope's own.
/// </summary>
[SignedIn(Caller.Client)]
public sealed record Integration(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder = "")
    : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;

/// <summary>An organization's server, its client registered at the organization's level: every project under it that a call names.</summary>
[SignedIn(Caller.ParentClient)]
public sealed record OrgIntegration(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;

/// <summary>The platform's own back office.</summary>
[SignedIn(Caller.Platform)]
public sealed record Backoffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>A context mapping nothing of the app's: the probes write and read by SQL, so the policies alone hold what they reach.</summary>
internal sealed class MembershipDb(DbContextOptions<MembershipDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

[Port]
public interface IMembershipNotes
{
    Task AddAsync(Guid id, string workspace, string text, CancellationToken ct);

    Task<long> CountAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfMembershipNotes(MembershipDb db) : IMembershipNotes
{
    public Task AddAsync(Guid id, string workspace, string text, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into member_notes (id, workspace, text) values ({id}, {workspace}, {text})", ct);

    // No filter of its own: the policy is the filter.
    public Task<long> CountAsync(CancellationToken ct) => db.Database.SqlQuery<long>($"select count(*) as \"Value\" from member_notes").SingleAsync(ct);
}

/// <summary>Grants every member's access by its kind alone, as LEVEE113 credits: the database holds a member to its partitions.</summary>
[Refuses("access.denied")]
internal sealed class MembershipAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            (_, Person) => null,
            ("member.admin" or "member.read", SystemPrincipal) when !request.Scope.Platform => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

public sealed record MemberSeen(long Notes, string? Role);

[Operation("membership.notes", "member.read")]
public sealed record ReadMemberNotes(string Workspace) : IOperation<MemberSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class ReadMemberNotesHandler(IMembershipNotes notes) : IOperationHandler<ReadMemberNotes, MemberSeen>
{
    public async Task<Result<MemberSeen>> HandleAsync(ReadMemberNotes operation, OperationContext context, CancellationToken ct) =>
        new MemberSeen(await notes.CountAsync(ct), RoleText.Of(context.Roles));
}

[Operation("membership.note_add", "member.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddMemberNote(string Workspace, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class AddMemberNoteHandler(IMembershipNotes notes) : IOperationHandler<AddMemberNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddMemberNote operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(context.NewId(), operation.Workspace, operation.Text, ct);
        return Unit.Value;
    }
}

/// <summary>Adds (or changes) a member, and fails afterwards when asked: what it granted rolls back with it.</summary>
[Operation("membership.grant", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.failed"])]
public sealed record GrantMember(string Workspace, string Subject, string Role, bool Fail = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class GrantMemberHandler(IMemberships memberships) : IOperationHandler<GrantMember, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, RoleText.Parse(operation.Role), ct);
        return operation.Fail ? Error.Conflict("probe.failed", "Failed after granting.") : Unit.Value;
    }
}

/// <summary>A partition's operation declaring only a vendor's effect that grants a member: writable, and declaring no write.</summary>
[Operation("membership.grant_outside", "member.admin", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record GrantMemberOutside(string Workspace, string Subject, string Role) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class GrantMemberOutsideHandler(IMemberships memberships) : IOperationHandler<GrantMemberOutside, string>
{
    public Task<Result<string>> HandleAsync(GrantMemberOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => memberships.GrantAsync(operation.Subject, RoleText.Parse(operation.Role), ct));
}

/// <summary>Sets a member's roles, the set as given, answering the refusal Levee throws for one it won't keep, or "granted".</summary>
[Operation("membership.grant_set", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantMemberSet(string Workspace, string Subject, IReadOnlyList<string> Roles) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class GrantMemberSetHandler(IMemberships memberships) : IOperationHandler<GrantMemberSet, string>
{
    public async Task<Result<string>> HandleAsync(GrantMemberSet operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            await memberships.GrantAsync(operation.Subject, [.. operation.Roles], ct);
            return "granted";
        }
        catch (Exception refused) when (refused is ArgumentException or InvalidOperationException)
        {
            return refused.Message;
        }
    }
}

[Operation("membership.revoke", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeMember(string Workspace, string Subject) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class RevokeMemberHandler(IMemberships memberships) : IOperationHandler<RevokeMember, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeMember operation, OperationContext context, CancellationToken ct) =>
        await memberships.RevokeAsync(operation.Subject, ct);
}

public sealed record WorkspaceMember(string Subject, string Role);

[Operation("membership.members", "member.read")]
public sealed record ListMembers(string Workspace) : IOperation<IReadOnlyList<WorkspaceMember>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class ListMembersHandler(IMemberships memberships) : IOperationHandler<ListMembers, IReadOnlyList<WorkspaceMember>>
{
    public async Task<Result<IReadOnlyList<WorkspaceMember>>> HandleAsync(ListMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<WorkspaceMember>>.Success([.. (await memberships.ListAsync(ct)).Select(m => new WorkspaceMember(m.Subject, RoleText.Of(m.Roles)!))]);
}

public sealed record MyWorkspace(string Workspace, string Role);

/// <summary>A workspace switcher: the caller's own partitions, before it's in any.</summary>
[Operation("membership.mine", "member.mine", Unscoped = true)]
public sealed record MyMemberships : IOperation<IReadOnlyList<MyWorkspace>>;

internal sealed class MyMembershipsHandler(IMemberships memberships) : IOperationHandler<MyMemberships, IReadOnlyList<MyWorkspace>>
{
    public async Task<Result<IReadOnlyList<MyWorkspace>>> HandleAsync(MyMemberships operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyWorkspace>>.Success([.. (await memberships.MineAsync(ct)).Select(m => new MyWorkspace(m.Partition, RoleText.Of(m.Roles)!))]);
}

/// <summary>The same, asked from inside a partition: refused, since a member's own partitions are read before it's in one.</summary>
[Operation("membership.mine_scoped", "member.read")]
public sealed record MyMembershipsFrom(string Workspace) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class MyMembershipsFromHandler(IMemberships memberships) : IOperationHandler<MyMembershipsFrom, long>
{
    public async Task<Result<long>> HandleAsync(MyMembershipsFrom operation, OperationContext context, CancellationToken ct) =>
        (await memberships.MineAsync(ct)).Count;
}

/// <summary>Every workspace's notes at once: never a member's, whatever the policy grants.</summary>
[Operation("membership.every_note", "member.read", Platform = true)]
public sealed record EveryMemberNote : IOperation<long>;

internal sealed class EveryMemberNoteHandler(IMembershipNotes notes) : IOperationHandler<EveryMemberNote, long>
{
    public async Task<Result<long>> HandleAsync(EveryMemberNote operation, OperationContext context, CancellationToken ct) => await notes.CountAsync(ct);
}
