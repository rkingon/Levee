namespace Levee;

/// <summary>
/// The roles a tenant defines for its own people: a name and the access words it grants, kept as data at its home, the
/// operation's parent where its partition has one and the partition itself where it doesn't, and fixed there once defined. A
/// role reaches its home's members and, at a parent, every partition under it; a member holds it by its id
/// (<see cref="TenantRole"/>) beside the declared ones, and what it grants is read as each call opens, so an edit holds from the
/// next. It grants only the words the app lets a tenant hand out (<see cref="MembershipRoles.Assignable"/>), and no caller
/// defines, edits, deletes or assigns one granting a word it doesn't hold.
/// </summary>
[Brief("Roles a tenant defines",
    Shape = "o.Membership(m => m.Role(...).Assignable(\"<word>\", ...)) declares what a tenant may hand out; ITenantRoles in a partition's write (a partition with no parent) or a member's write at the organization's level (Level = ScopeLevel.Parent): DefineAsync(name, access) answers its TenantRole, EditAsync(role, name, access), DeleteAsync(role) (role.held while held or invited); ListAsync() in any operation there; assigned as IMemberships.GrantAsync(subject, [\"<YourRole>\", new TenantRole(id)]).",
    Index = "`ITenantRoles` in the owning level's write",
    Doc = "docs/security.md#Roles a tenant defines")]
public interface ITenantRoles
{
    /// <summary>
    /// The roles that may be assigned here, each with the words it grants (those the app still lets a tenant hand out): from an
    /// operation in a partition, those homed at the partition and at its parent; at a parent's level, from a member's operation
    /// there, the parent's.
    /// </summary>
    Task<IReadOnlyList<TenantRoleDefinition>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Defines a role named <paramref name="name"/> granting <paramref name="access"/>, homed at the owning level: from a
    /// partition's write while the partition has no parent (<see cref="LeveeErrors.RoleAtParent"/> while it has one), or at a
    /// parent's level from a member's write there. Refused for a name the home has already (<see cref="LeveeErrors.RoleTaken"/>),
    /// a word the app doesn't let a tenant hand out (<see cref="LeveeErrors.AccessUnassignable"/>), and a word the caller doesn't
    /// hold (<see cref="LeveeErrors.AccessBeyondIssuer"/>).
    /// </summary>
    Task<Result<TenantRole>> DefineAsync(string name, IReadOnlyCollection<string> access, CancellationToken ct);

    /// <summary>
    /// Renames <paramref name="role"/> and replaces the words it grants, the whole set, from a write at its home's level; every
    /// member holding it holds what it grants now from their next call, and what's issued next (a key, an invitation) is held to
    /// it. Refused as <see cref="DefineAsync(string, IReadOnlyCollection{string}, CancellationToken)"/> is, for a role not homed
    /// here (<see cref="LeveeErrors.RoleUnknown"/>), and where the caller doesn't hold a word it grants now.
    /// </summary>
    Task<Result<Unit>> EditAsync(TenantRole role, string name, IReadOnlyCollection<string> access, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="role"/>, from a write at its home's level: false where none by that id is homed here. Refused while
    /// a member it reaches holds it or a pending invitation names it (<see cref="LeveeErrors.RoleHeld"/>), and where the caller
    /// doesn't hold a word it grants.
    /// </summary>
    Task<Result<bool>> DeleteAsync(TenantRole role, CancellationToken ct);

    /// <summary>
    /// The roles <paramref name="parent"/> (an organization) defined, from a platform operation (<c>Platform = true</c>): what a
    /// platform grant or invitation naming it may assign.
    /// </summary>
    Task<IReadOnlyList<TenantRoleDefinition>> ListAsync(string parent, CancellationToken ct);
}

/// <summary>A role a tenant defined, its name and the access words it grants.</summary>
public sealed record TenantRoleDefinition(TenantRole Role, string Name, IReadOnlySet<string> Access)
{
    /// <summary>Where it's homed: the partition, or its parent (<see cref="ScopeLevel.Parent"/>), reaching every partition under it.</summary>
    public ScopeLevel Level { get; init; }
}
