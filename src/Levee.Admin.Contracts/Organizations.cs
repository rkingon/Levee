using System.Text.Json.Serialization;

namespace Levee.Admin;

/// <summary>
/// The organizations Levee holds a member, a project or a pending invitation for, in the order of their keys, a page at a time:
/// Levee's own record of them, never the app's (its names, its plans).
/// </summary>
[LeveeModuleOperation("organizations")]
[Operation("levee.orgs.list", "levee.directory.read", Platform = true,
    Summary = "The organizations with a member, a project or a pending invitation, a page at a time by key.")]
public sealed record ListOrganizations(string? After = null, int Limit = 50) : IOperation<OrganizationsPage>;

/// <param name="Organizations">This page's, in the order of their keys.</param>
/// <param name="Next">The key to list past for the next page; null for the last.</param>
public sealed record OrganizationsPage(IReadOnlyList<OrganizationListed> Organizations, string? Next);

/// <param name="Organization">Its key.</param>
/// <param name="Members">How many members it has.</param>
/// <param name="Owners">Some of its owners (the top role), at most 10.</param>
/// <param name="Projects">How many of the app's partitions are under it.</param>
/// <param name="PendingInvitations">Its pending invitations; null where Levee.Invitations isn't composed.</param>
public sealed record OrganizationListed(string Organization, int Members, IReadOnlyList<string> Owners, int Projects, int? PendingInvitations);

/// <summary>
/// Makes <c>Owner</c> the first member of the organization <c>Organization</c>, as the top role: refused where it has a member
/// already (<c>scope.taken</c>). Where the app keeps a row of its own for an organization, its founding hook makes it in the same
/// transaction.
/// </summary>
[LeveeModuleOperation("organizations")]
[Operation("levee.orgs.found", "levee.directory.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Summary = "Founds an organization with its first owner.", Errors = [AdminErrors.FoundingRefused])]
public sealed record FoundOrganization(string Organization, string Owner) : IOperation<Unit>;

/// <summary>The codes Levee's administration's operations fail with beside Levee's own.</summary>
public static class AdminErrors
{
    /// <summary>The app's founding hook refused the organization (its message says why): nothing was founded.</summary>
    public const string FoundingRefused = "orgs.refused";
}

[LeveeModuleOperation("organizations")]
[Operation("levee.members.list", "levee.directory.read", Platform = true, Summary = "An organization's members, each with their roles.")]
public sealed record ListMembers(string Organization) : IOperation<IReadOnlyList<MemberListed>>;

public sealed record MemberListed(string Subject, IReadOnlyList<OrganizationRole> Roles);

/// <summary>A role a member holds, or an invitation grants, in an organization: one the app declares, by its name, or one the organization defined, by its id.</summary>
[JsonDerivedType(typeof(DeclaredOrganizationRole), "declared")]
[JsonDerivedType(typeof(TenantOrganizationRole), "tenant")]
public abstract record OrganizationRole;

/// <summary>A role the app declares (its <c>LeveeOptions.Membership</c>), by the name it's declared with.</summary>
public sealed record DeclaredOrganizationRole(string Name) : OrganizationRole;

/// <summary>A role the organization defined (Levee's <c>ITenantRoles</c>), by the id it was defined with.</summary>
public sealed record TenantOrganizationRole(Guid Id) : OrganizationRole;

/// <summary>
/// Makes <c>Subject</c> a member of the organization holding <c>Roles</c>, or replaces the roles they hold with them, the whole
/// set: refused where it names none (revoke them instead), where it leaves the organization no owner (<c>scope.last_owner</c>),
/// and for a role granting a word the caller's connection doesn't hold.
/// </summary>
[LeveeModuleOperation("organizations")]
[Operation("levee.members.grant", "levee.directory.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Grants a member of an organization their roles, or replaces theirs.")]
public sealed record GrantMember(string Organization, string Subject, IReadOnlyList<OrganizationRole> Roles) : IOperation<Unit>;

/// <summary>Removes <c>Subject</c> from the organization: false where they weren't a member; refused for its last owner.</summary>
[LeveeModuleOperation("organizations")]
[Operation("levee.members.revoke", "levee.directory.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Removes a member from an organization.")]
public sealed record RevokeMember(string Organization, string Subject) : IOperation<bool>;
