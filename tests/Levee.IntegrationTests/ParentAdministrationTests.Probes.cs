namespace Levee.IntegrationTests;

/// <summary>The platform's own staff, signed in as people are and holding no membership.</summary>
public sealed record OrgStaff(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>A back-office client its credential limits to the access words it was issued.</summary>
public sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal;

/// <summary>Grants the platform's administration to staff, a back-office client and the system, and every person their own.</summary>
[Refuses("access.denied")]
internal sealed class OrgAdminAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("org.platform", OrgStaff or BackOffice or SystemPrincipal) => null,
            // Levee's own administration, to the app's staff record alone: the gate refuses anyone else whatever this grants.
            ("levee.directory.read" or "levee.directory.write", StaffMember) when request.Scope.Platform => null,
            ("levee.directory.read" or "levee.directory.write", OrgStaff) => null,
            (_, Person) => null,
            ("org.create", SystemPrincipal) => null,
            ("member.read", SystemPrincipal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

[Operation("org_admin.members", "org.platform", Platform = true)]
public sealed record PlatformOrgMembers(string Organization) : IOperation<IReadOnlyList<string>>;

internal sealed class PlatformOrgMembersHandler(IMemberships memberships) : IOperationHandler<PlatformOrgMembers, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlatformOrgMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await memberships.ListAsync(operation.Organization, ct)).Select(m => $"{m.Subject}:{RoleText.Of(m.Roles)}")]);
}

[Operation("org_admin.grant", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformGrant(string Organization, string Subject, string Role) : IOperation<Unit>;

internal sealed class PlatformGrantHandler(IMemberships memberships) : IOperationHandler<PlatformGrant, Unit>
{
    public Task<Result<Unit>> HandleAsync(PlatformGrant operation, OperationContext context, CancellationToken ct) =>
        memberships.GrantAsync(operation.Organization, operation.Subject, RoleText.Parse(operation.Role), ct);
}

[Operation("org_admin.found", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformFound(string Organization, string Owner) : IOperation<Unit>;

internal sealed class PlatformFoundHandler(IMemberships memberships) : IOperationHandler<PlatformFound, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformFound operation, OperationContext context, CancellationToken ct)
    {
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}

[Operation("org_admin.revoke", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformRevoke(string Organization, string Subject) : IOperation<bool>;

internal sealed class PlatformRevokeHandler(IMemberships memberships) : IOperationHandler<PlatformRevoke, bool>
{
    public async Task<Result<bool>> HandleAsync(PlatformRevoke operation, OperationContext context, CancellationToken ct) =>
        await memberships.RevokeAsync(operation.Organization, operation.Subject, ct);
}

[Operation("org_admin.invite", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformInvite(string Organization, [property: Personal] string Address, string Role) : IOperation<Guid>;

internal sealed class PlatformInviteHandler(IInvitations invitations) : IOperationHandler<PlatformInvite, Guid>
{
    public async Task<Result<Guid>> HandleAsync(PlatformInvite operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Organization, operation.Address, RoleText.Parse(operation.Role), context.Now.AddDays(7), ct);
        return invited.IsSuccess ? invited.Value.Id : invited.Error;
    }
}

[Operation("org_admin.revoke_invitation", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformRevokeInvitation(string Organization, Guid Invitation) : IOperation<bool>;

internal sealed class PlatformRevokeInvitationHandler(IInvitations invitations) : IOperationHandler<PlatformRevokeInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(PlatformRevokeInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.RevokeAsync(operation.Organization, operation.Invitation, ct);
}

[Operation("org_admin.invitations", "org.platform", Platform = true)]
public sealed record PlatformOrgInvitations(string Organization) : IOperation<IReadOnlyList<string>>;

internal sealed class PlatformOrgInvitationsHandler(IInvitations invitations) : IOperationHandler<PlatformOrgInvitations, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlatformOrgInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await invitations.ListAsync(operation.Organization, ct)).Select(i => $"{i.Address}:{RoleText.Of(i.Roles)}:{i.State}:{i.InvitedBy}")]);
}

/// <summary>A platform read that tries to change a parent's membership: refused, since a read commits nothing.</summary>
[Operation("org_admin.grant_in_read", "org.platform", Platform = true)]
public sealed record PlatformGrantInRead(string Organization, string Subject, string Role) : IOperation<Unit>;

internal sealed class PlatformGrantInReadHandler(IMemberships memberships) : IOperationHandler<PlatformGrantInRead, Unit>
{
    public Task<Result<Unit>> HandleAsync(PlatformGrantInRead operation, OperationContext context, CancellationToken ct) =>
        memberships.GrantAsync(operation.Organization, operation.Subject, RoleText.Parse(operation.Role), ct);
}

/// <summary>The platform's operations declaring only a vendor's effect that invite to, or found, a parent: writable, and declaring no write.</summary>
[Operation("org_admin.invite_outside", "org.platform", Platform = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformInviteOutside(string Organization, [property: Personal] string Address) : IOperation<string>;

internal sealed class PlatformInviteOutsideHandler(IInvitations invitations) : IOperationHandler<PlatformInviteOutside, string>
{
    public Task<Result<string>> HandleAsync(PlatformInviteOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => invitations.InviteAsync(operation.Organization, operation.Address, ["owner"], context.Now.AddDays(7), ct));
}

[Operation("org_admin.found_outside", "org.platform", Platform = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformFoundOutside(string Organization, string Owner) : IOperation<string>;

internal sealed class PlatformFoundOutsideHandler(IMemberships memberships) : IOperationHandler<PlatformFoundOutside, string>
{
    public Task<Result<string>> HandleAsync(PlatformFoundOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => memberships.FoundParentAsync(operation.Organization, operation.Owner, ct));
}

/// <summary>A member's write at its organization's level naming a parent, as only the platform may: refused.</summary>
[Operation("org_admin.member_names_parent", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MemberNamesParent(string Organization, string Other) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class MemberNamesParentHandler(IMemberships memberships) : IOperationHandler<MemberNamesParent, Unit>
{
    public Task<Result<Unit>> HandleAsync(MemberNamesParent operation, OperationContext context, CancellationToken ct) =>
        memberships.GrantAsync(operation.Other, context.Principal.Subject, ["owner"], ct);
}

/// <summary>
/// A platform write that invites the first owner of one organization, then sends a grant to another (or a founding of the
/// same one), each in a transaction of its own.
/// </summary>
[Operation("org_admin.nested", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformNested(string Organization, string Other, bool Found) : IOperation<Unit>;

internal sealed class PlatformNestedHandler(IInvitations invitations, Dispatcher dispatcher) : IOperationHandler<PlatformNested, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformNested operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Organization, "first@example.test", ["owner"], context.Now.AddDays(7), ct);
        if (!invited.IsSuccess)
        {
            return invited.Error;
        }
        return operation.Found
            ? await dispatcher.SendAsync(new CreateOrg(operation.Organization, "first"), new SystemPrincipal("ops"), ct)
            : await dispatcher.SendAsync(new PlatformGrant(operation.Other, "ada", "owner"), context.Principal, ct);
    }
}

/// <summary>A platform write that regrants an owner, then sends a write in a project the organization reaches, as that owner.</summary>
[Operation("org_admin.grant_then_write", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformGrantThenWrite(string Organization, string Project, string Owner) : IOperation<Unit>;

internal sealed class PlatformGrantThenWriteHandler(IMemberships memberships, Dispatcher dispatcher) : IOperationHandler<PlatformGrantThenWrite, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformGrantThenWrite operation, OperationContext context, CancellationToken ct)
    {
        var granted = await memberships.GrantAsync(operation.Organization, operation.Owner, ["owner"], ct);
        return granted.IsSuccess ? await dispatcher.SendAsync(new AddProjectNote(operation.Project), new Person(operation.Owner), ct) : granted.Error;
    }
}

/// <summary>
/// The sign-in decision's shape: an unscoped read sent as the system, which asks the platform's read of an organization it
/// already knows by sending it.
/// </summary>
[Operation("org_admin.decide", "member.read", Unscoped = true, Internal = true)]
public sealed record DecideFromOrg(string Organization) : IOperation<IReadOnlyList<string>>;

internal sealed class DecideFromOrgHandler(Dispatcher dispatcher) : IOperationHandler<DecideFromOrg, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(DecideFromOrg operation, OperationContext context, CancellationToken ct)
    {
        var members = await dispatcher.SendAsync(new PlatformOrgMembers(operation.Organization), context.Principal, ct);
        var invited = await dispatcher.SendAsync(new PlatformOrgInvitations(operation.Organization), context.Principal, ct);
        if (!members.IsSuccess)
        {
            return members.Error;
        }
        return invited.IsSuccess ? Result<IReadOnlyList<string>>.Success([.. members.Value, .. invited.Value]) : invited.Error;
    }
}

/// <summary>A project's kept read that reaches an organization's invitations through a read in between.</summary>
[Operation("org_admin.kept_invitations", "project.read")]
[Cached(Seconds = 600)]
public sealed record KeptOrgInvitations(string Project, string Organization) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class KeptOrgInvitationsHandler(Dispatcher dispatcher) : IOperationHandler<KeptOrgInvitations, IReadOnlyList<string>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(KeptOrgInvitations operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new OrgInvitationsBetween(operation.Project, operation.Organization), context.Principal, ct);
}

[Operation("org_admin.invitations_between", "project.read")]
public sealed record OrgInvitationsBetween(string Project, string Organization) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class OrgInvitationsBetweenHandler(Dispatcher dispatcher) : IOperationHandler<OrgInvitationsBetween, IReadOnlyList<string>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(OrgInvitationsBetween operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new PlatformOrgInvitations(operation.Organization), new SystemPrincipal("ops"), ct);
}
