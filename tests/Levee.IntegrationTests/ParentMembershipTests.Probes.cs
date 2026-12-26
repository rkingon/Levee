using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A context mapping nothing of the app's: the probes read by SQL, so the policies alone hold what they reach.</summary>
internal sealed class OrgDb(DbContextOptions<OrgDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

[Port]
public interface IOrgNotes
{
    /// <summary>The organization's notes the transaction sees: no filter of its own, the parent's policy is the filter.</summary>
    Task<long> OrgCountAsync(CancellationToken ct);

    /// <summary>The project notes the transaction sees.</summary>
    Task<long> ProjectCountAsync(CancellationToken ct);

    Task AddProjectNoteAsync(Guid id, string project, CancellationToken ct);
}

[Adapter]
internal sealed class EfOrgNotes(OrgDb db) : IOrgNotes
{
    public Task<long> OrgCountAsync(CancellationToken ct) => db.Database.SqlQuery<long>($"select count(*) as \"Value\" from org_notes").SingleAsync(ct);

    public Task<long> ProjectCountAsync(CancellationToken ct) => db.Database.SqlQuery<long>($"select count(*) as \"Value\" from project_notes").SingleAsync(ct);

    public Task AddProjectNoteAsync(Guid id, string project, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into project_notes (id, project, text) values ({id}, {project}, 'added')", ct);
}

/// <summary>A person held to an organization by a credential of its own as well: the hold decides, never its membership.</summary>
public sealed record HeldMember(string Subject, string ParentKey) : Principal(Subject), IMemberPrincipal, IParentScopedPrincipal;

/// <summary>Grants every person by kind, as LEVEE113 credits: the database holds a member to its organizations and projects.</summary>
[Refuses("access.denied")]
internal sealed class OrgAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            (_, Person or HeldMember or Integration) => null,
            ("org.create", SystemPrincipal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

public sealed record OrgSeen(long Notes, string? Role, string? ParentRole);

[Operation("org_probe.project_notes", "project.read")]
public sealed record ReadProjectNotes(string Project) : IOperation<OrgSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ReadProjectNotesHandler(IOrgNotes notes) : IOperationHandler<ReadProjectNotes, OrgSeen>
{
    public async Task<Result<OrgSeen>> HandleAsync(ReadProjectNotes operation, OperationContext context, CancellationToken ct) =>
        new OrgSeen(await notes.ProjectCountAsync(ct), RoleText.Of(context.Held?.Direct) ?? RoleText.Of(context.Held?.Inherited), RoleText.Of(context.Held?.Inherited));
}

[Operation("org_probe.project_note_add", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddProjectNote(string Project) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class AddProjectNoteHandler(IOrgNotes notes) : IOperationHandler<AddProjectNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddProjectNote operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddProjectNoteAsync(context.NewId(), operation.Project, ct);
        return Unit.Value;
    }
}

[Operation("org_probe.project_billing", "project.billing")]
public sealed record ReadProjectBilling(string Project) : IOperation<OrgSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ReadProjectBillingHandler(IOrgNotes notes) : IOperationHandler<ReadProjectBilling, OrgSeen>
{
    public async Task<Result<OrgSeen>> HandleAsync(ReadProjectBilling operation, OperationContext context, CancellationToken ct) =>
        new OrgSeen(await notes.ProjectCountAsync(ct), RoleText.Of(context.Held?.Direct) ?? RoleText.Of(context.Held?.Inherited), RoleText.Of(context.Held?.Inherited));
}

[Operation("org_probe.found_project", "project.found", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundProject(string Project) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class FoundProjectHandler : IOperationHandler<FoundProject, Unit>
{
    public Task<Result<Unit>> HandleAsync(FoundProject operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>The caller's roles in a project, as the handler reads them: its own there and its organization's, together.</summary>
[Operation("org_probe.project_roles", "project.billing")]
public sealed record ProjectRoles(string Project) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ProjectRolesHandler : IOperationHandler<ProjectRoles, string>
{
    public Task<Result<string>> HandleAsync(ProjectRoles operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(RoleText.Of(context.Roles) ?? "");
}

[Operation("org_probe.project_invite", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InviteToProject(string Project, [property: Personal] string Address, string Role) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class InviteToProjectHandler(IInvitations invitations) : IOperationHandler<InviteToProject, Unit>
{
    public async Task<Result<Unit>> HandleAsync(InviteToProject operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, RoleText.Parse(operation.Role), context.Now.AddDays(7), ct);
        return invited.IsSuccess ? Unit.Value : invited.Error;
    }
}

[Operation("org_probe.project_join", "project.join", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record JoinProject(string Project) : IOperation<OrgSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class JoinProjectHandler(IOrgNotes notes) : IOperationHandler<JoinProject, OrgSeen>
{
    public async Task<Result<OrgSeen>> HandleAsync(JoinProject operation, OperationContext context, CancellationToken ct) =>
        new OrgSeen(await notes.ProjectCountAsync(ct), RoleText.Of(context.Held?.Direct), RoleText.Of(context.Held?.Inherited));
}

[Operation("org_probe.org_notes", "org.read", Level = ScopeLevel.Parent)]
public sealed record ReadOrgNotes(string Organization) : IOperation<OrgSeen>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ReadOrgNotesHandler(IOrgNotes notes) : IOperationHandler<ReadOrgNotes, OrgSeen>
{
    public async Task<Result<OrgSeen>> HandleAsync(ReadOrgNotes operation, OperationContext context, CancellationToken ct) =>
        new OrgSeen(await notes.OrgCountAsync(ct) + await notes.ProjectCountAsync(ct) * 1000, RoleText.Of(context.Held?.Direct) ?? RoleText.Of(context.Held?.Inherited), RoleText.Of(context.Held?.Inherited));
}

[Operation("org_probe.org_members", "org.read", Level = ScopeLevel.Parent)]
public sealed record ListOrgMembers(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ListOrgMembersHandler(IMemberships memberships, IInvitations invitations) : IOperationHandler<ListOrgMembers, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(ListOrgMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await memberships.ListAsync(ct)).Select(m => $"{m.Subject}:{RoleText.Of(m.Roles)}"),
            .. (await invitations.ListAsync(ct)).Select(i => $"invited:{RoleText.Of(i.Roles)}:{i.State}")]);
}

[Operation("org_probe.org_grant", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantOrgMember(string Organization, string Subject, string Role) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class GrantOrgMemberHandler(IMemberships memberships) : IOperationHandler<GrantOrgMember, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantOrgMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, RoleText.Parse(operation.Role), ct);
        return Unit.Value;
    }
}

[Operation("org_probe.org_revoke", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeOrgMember(string Organization, string Subject) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class RevokeOrgMemberHandler(IMemberships memberships) : IOperationHandler<RevokeOrgMember, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeOrgMember operation, OperationContext context, CancellationToken ct) =>
        await memberships.RevokeAsync(operation.Subject, ct);
}

[Operation("org_probe.org_invite", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InviteToOrg(string Organization, [property: Personal] string Address, string Role) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class InviteToOrgHandler(IInvitations invitations) : IOperationHandler<InviteToOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(InviteToOrg operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, RoleText.Parse(operation.Role), context.Now.AddDays(7), ct);
        return invited.IsSuccess ? Unit.Value : invited.Error;
    }
}

[Operation("org_probe.org_join", "org.join", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record JoinOrg(string Organization, bool Promote = false) : IOperation<OrgSeen>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class JoinOrgHandler(IMemberships memberships, IOrgNotes notes) : IOperationHandler<JoinOrg, OrgSeen>
{
    public async Task<Result<OrgSeen>> HandleAsync(JoinOrg operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Promote)
        {
            await memberships.GrantAsync(context.Principal.Subject, ["owner"], ct);
        }
        return new OrgSeen(await notes.OrgCountAsync(ct), RoleText.Of(context.Held?.Direct) ?? RoleText.Of(context.Held?.Inherited), RoleText.Of(context.Held?.Inherited));
    }
}

[Operation("org_probe.org_signal", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SignalFromOrg(string Organization) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class SignalFromOrgHandler(IChangeSignals signals) : IOperationHandler<SignalFromOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SignalFromOrg operation, OperationContext context, CancellationToken ct)
    {
        await signals.RaiseAsync("org_probe.changed", operation.Organization, ct);
        return Unit.Value;
    }
}

/// <summary>The platform's write that makes an organization, its first owner made with it.</summary>
[Operation("org_probe.org_create", "org.create", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CreateOrg(string Organization, string Owner) : IOperation<Unit>;

internal sealed class CreateOrgHandler(IMemberships memberships) : IOperationHandler<CreateOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CreateOrg operation, OperationContext context, CancellationToken ct)
    {
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}

[Operation("org_probe.mine", "member.read", Unscoped = true)]
public sealed record MyPlaces : IOperation<IReadOnlyList<string>>;

internal sealed class MyPlacesHandler(IMemberships memberships, IInvitations invitations) : IOperationHandler<MyPlaces, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(MyPlaces operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await memberships.MineAsync(ct)).Select(m => $"{m.Level}:{m.Partition}:{RoleText.Of(m.Roles)}"),
            .. (await invitations.MineAsync(ct)).Select(i => $"invited {i.Level}:{i.Partition}:{RoleText.Of(i.Roles)}")]);
}

/// <summary>A client registered in a project, bounded by what its issuer holds there, an organization's role included.</summary>
[Operation("org_probe.register_client", "project.billing", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RegisterProjectClient(Guid Id, string Project, IReadOnlyList<string> Access) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class RegisterProjectClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterProjectClient, Guid>
{
    public async Task<Result<Guid>> HandleAsync(RegisterProjectClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, operation.Access, ct);
        return issued.IsSuccess ? issued.Value.Id : issued.Error;
    }
}

/// <summary>A write at the organization's level that sends a project's read from its handler: what the dispatcher answers it.</summary>
[Operation("org_probe.org_sends", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SendFromOrgWrite(string Organization, string Project) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class SendFromOrgWriteHandler(Dispatcher dispatcher) : IOperationHandler<SendFromOrgWrite, string>
{
    public async Task<Result<string>> HandleAsync(SendFromOrgWrite operation, OperationContext context, CancellationToken ct)
    {
        var read = await dispatcher.SendAsync(new ReadProjectNotes(operation.Project), context.Principal, ct);
        return read.IsSuccess ? "sent" : read.Error.Code;
    }
}

/// <summary>A project's write that sends a write at its organization's level from its handler.</summary>
[Operation("org_probe.project_sends_org_write", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SendOrgWriteFromProject(string Project, string Organization) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class SendOrgWriteFromProjectHandler(Dispatcher dispatcher) : IOperationHandler<SendOrgWriteFromProject, string>
{
    public async Task<Result<string>> HandleAsync(SendOrgWriteFromProject operation, OperationContext context, CancellationToken ct)
    {
        var grant = await dispatcher.SendAsync(new GrantOrgMember(operation.Organization, "fay", "reader"), context.Principal, ct);
        return grant.IsSuccess ? "sent" : grant.Error.Code;
    }
}
