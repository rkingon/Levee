using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The one way a set of roles asked for is read before it's assigned, by every port that assigns one (a grant, an invitation, at
/// a partition, at a parent's level, or a parent the platform names): each declared one by its declaration, each tenant's by its
/// row where it may be granted, held for share in a write so an edit or a removal waits for the assignment, and what each grants.
/// </summary>
internal static class TenantRoleResolution
{
    /// <param name="parent">The parent a platform operation names; null for the operation's own place.</param>
    public static async Task<Result<ResolvedRole[]>> ResolveAsync(DbContext db, LeveeOptions options, RoleSet requested, string? parent, CancellationToken ct)
    {
        var ids = requested.TenantIds;
        var rows = ids.Length == 0 ? [] : (parent is null
            ? await db.Database.SqlQuery<TenantRoleRow>(FormattableStringFactory.Create(
                $"select {TenantRoleRow.Columns} from {db.LeveeSchemaName()}.levee_tenant_role_resolve({{0}}, false)", (object)ids)).ToListAsync(ct)
            : await db.Database.SqlQuery<TenantRoleRow>(FormattableStringFactory.Create(
                $"select {TenantRoleRow.Columns} from {db.LeveeSchemaName()}.levee_tenant_role_admin_resolve({{0}}, {{1}})", parent, ids)).ToListAsync(ct))
            .ToDictionary(r => r.Id);
        if (Array.FindIndex(ids, id => !rows.ContainsKey(id)) is >= 0 and var at)
        {
            return Error.Validation(LeveeErrors.RoleUnknown, parent is null
                ? $"The role {ids[at]} isn't one defined here or at the parent. Fix: name a role ITenantRoles.ListAsync lists here."
                : $"The role {ids[at]} isn't one {parent} defined. Fix: name a role ITenantRoles.ListAsync({parent}) lists.");
        }
        return requested.Select(role => role switch
        {
            TenantRole tenant => new ResolvedRole(tenant, rows[tenant.Id].Name, options.Roles.TenantGrants(rows[tenant.Id].Access)),
            DeclaredRole declared => new ResolvedRole(declared, declared.Name, options.Roles.GrantsOf(declared.Name)),
            _ => throw new ArgumentException($"A role set holds a {role.GetType().Name}, a kind of role Levee doesn't know.", nameof(requested)),
        }).ToArray();
    }
}

/// <summary>A tenant's role as Levee's functions answer it.</summary>
internal sealed class TenantRoleRow
{
    public const string Columns = "id as \"Id\", name as \"Name\", access as \"Access\", parent as \"Parent\"";

    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string[] Access { get; init; } = [];
    public bool Parent { get; init; }
}

/// <summary>
/// The roles tenants define, through Levee's functions, in the operation's own transaction: the runtime role reaches the table
/// not at all, so a partition's operation reaches only the roles homed at it and its parent, a member's at a parent's level only
/// the parent's.
/// </summary>
internal sealed class PostgresTenantRoles<TContext>(TContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog) : ITenantRoles
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<TenantRoleDefinition>> ListAsync(CancellationToken ct)
    {
        var context = Here("list the roles", write: false);
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(MembershipChecks.TenantRolesCached.Format(context.Descriptor.Name));
        }
        return Defined(await db.Database.SqlQuery<TenantRoleRow>(FormattableStringFactory.Create(
            $"select {TenantRoleRow.Columns} from {Schema}.levee_tenant_role_list()")).ToListAsync(ct));
    }

    public async Task<IReadOnlyList<TenantRoleDefinition>> ListAsync(string parent, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var context = await ParentAdministration.OpenAsync(db, Running("list a parent's roles"), nameof(ITenantRoles), "list the roles of", parent, write: false, ct,
            (LeveeSchema.TenantRoleFunctions(Schema), schema => PostgresChecks.ParentAdminNotInstalled.Format(Running("list a parent's roles").Descriptor.Name, nameof(ITenantRoles), "list the roles of", parent, schema)));
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(MembershipChecks.TenantRolesCached.Format(context.Descriptor.Name));
        }
        return Defined(await db.Database.SqlQuery<TenantRoleRow>(FormattableStringFactory.Create(
            $"select {TenantRoleRow.Columns} from {Schema}.levee_tenant_role_admin_list({{0}})", parent)).ToListAsync(ct));
    }

    public async Task<Result<TenantRole>> DefineAsync(string name, IReadOnlyCollection<string> access, CancellationToken ct)
    {
        var context = Here("define", write: true);
        var words = Words(context, "define", name, access);
        if (!words.IsSuccess)
        {
            return words.Error;
        }
        var role = new TenantRole(context.NewId());
        var refused = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_tenant_role_define({{0}}, {{1}}, {{2}}) as \"Value\"", role.Id, name, words.Value)).SingleAsync(ct);
        return Refused(refused, name, role) is { } error ? error : role;
    }

    public async Task<Result<Unit>> EditAsync(TenantRole role, string name, IReadOnlyCollection<string> access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(role);
        var context = Here("edit", write: true);
        var words = Words(context, "edit", name, access);
        if (!words.IsSuccess)
        {
            return words.Error;
        }
        if (await OwnAsync(context, role, "edit", ct) is { } refused)
        {
            return refused;
        }
        var edited = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_tenant_role_edit({{0}}, {{1}}, {{2}}) as \"Value\"", role.Id, name, words.Value)).SingleAsync(ct);
        return Refused(edited, name, role) is { } error ? error : Unit.Value;
    }

    public async Task<Result<bool>> DeleteAsync(TenantRole role, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(role);
        var context = Here("delete", write: true);
        if (CredentialLimits.BoundTo(context.Principal).Any())
        {
            return Bound();
        }
        if (await OwnAsync(context, role, "delete", ct) is { } refused)
        {
            return refused.Code == LeveeErrors.RoleUnknown ? false : refused;
        }
        var deleted = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_tenant_role_delete({{0}}) as \"Value\"", role.Id)).SingleAsync(ct);
        return deleted switch
        {
            null => true,
            "unknown" => false,
            _ => Refused(deleted, "", role)!,
        };
    }

    /// <summary>
    /// <paramref name="role"/> as its home holds it, its row held for update so the words read are the ones a change replaces:
    /// refused where it isn't homed here, or grants a word the caller doesn't hold.
    /// </summary>
    private async Task<Error?> OwnAsync(OperationContext context, TenantRole role, string verb, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<TenantRoleRow>(FormattableStringFactory.Create(
            $"select {TenantRoleRow.Columns} from {Schema}.levee_tenant_role_resolve({{0}}, true)", (object)new[] { role.Id })).ToListAsync(ct);
        if (rows is not [var row])
        {
            return Error.Validation(LeveeErrors.RoleUnknown, $"The role {role.Id} isn't one defined here, at this level. Fix: {verb} a role ITenantRoles.ListAsync lists as this level's.");
        }
        var held = CredentialLimits.HeldBy(context, catalog, options);
        return held is not null && options.Roles.TenantGrants(row.Access).Order(StringComparer.Ordinal).FirstOrDefault(w => !held.Contains(w)) is { } beyond
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't {verb} {row.Name}, which grants it.")
            : null;
    }

    /// <summary>The words a role is given, distinct and in one order, refused as the app and the caller's hold refuse them.</summary>
    private Result<string[]> Words(OperationContext context, string verb, string name, IReadOnlyCollection<string> access)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(access);
        if (options.Roles.AssignableAccess.Count == 0)
        {
            throw new InvalidOperationException(MembershipChecks.TenantRolesUnassignable.Format(context.Descriptor.Name, verb));
        }
        if (string.IsNullOrWhiteSpace(name) || name.Length > LeveeSchema.TenantRoleNameLongest)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"A role's name is 1 to {LeveeSchema.TenantRoleNameLongest} characters, not only spaces.");
        }
        // A wire's array can carry a null its type says it can't.
        if (access.Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(LeveeErrors.AccessUnassignable, "An access word is blank.");
        }
        var words = access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (words.FirstOrDefault(ReservedAccess.Is) is { } reserved)
        {
            return Error.Forbidden(LeveeErrors.AccessReserved, $"'{reserved}' is the access of Levee's own administration, which no tenant's role grants.");
        }
        if (words.Length == 0)
        {
            return Error.Validation(LeveeErrors.AccessUnassignable, "A role grants at least one access word.");
        }
        if (words.FirstOrDefault(w => !options.Roles.AssignableAccess.Contains(w)) is { } unassignable)
        {
            return Error.Validation(LeveeErrors.AccessUnassignable,
                $"'{unassignable}' isn't an access word the app lets a tenant's role grant: one of {string.Join(", ", options.Roles.AssignableAccess.Order(StringComparer.Ordinal))}.");
        }
        if (CredentialLimits.BoundTo(context.Principal).Any())
        {
            return Bound();
        }
        return CredentialLimits.HeldBy(context, catalog, options) is { } held && words.FirstOrDefault(w => !held.Contains(w)) is { } beyond
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't {verb} a role that grants it.")
            : words;
    }

    private static Error Bound() =>
        Error.Forbidden(LeveeErrors.AccessBeyondIssuer, "The caller's credential is bound to one scope key, and a role reaches every mode of its partition.");

    private static Error? Refused(string? refused, string name, TenantRole role) => refused switch
    {
        null => null,
        "at_parent" => Error.Conflict(LeveeErrors.RoleAtParent, "This partition is under a parent, whose roles are defined at its level. Fix: define it from a member's write at the parent's level (Level = ScopeLevel.Parent)."),
        "taken" => Error.Conflict(LeveeErrors.RoleTaken, $"A role here is named {name} already. Fix: name it otherwise, or edit that one."),
        "unknown" => Error.Validation(LeveeErrors.RoleUnknown, $"The role {role.Id} isn't one defined here, at this level."),
        "held" => Error.Conflict(LeveeErrors.RoleHeld, $"The role {role.Id} is held by a member it reaches, or named by a pending invitation there. Fix: grant them other roles, and revoke or refresh the invitation, first."),
        _ => throw new InvalidOperationException($"Levee's function answered '{refused}', which no release of Levee answers."),
    };

    /// <summary>Each role as its home keeps it, granting the words the app still lets a tenant hand out, so saving it back drops one it doesn't.</summary>
    private List<TenantRoleDefinition> Defined(List<TenantRoleRow> rows) =>
        [.. rows.Select(r => new TenantRoleDefinition(new TenantRole(r.Id), r.Name, options.Roles.TenantGrants(r.Access)) { Level = r.Parent ? ScopeLevel.Parent : ScopeLevel.Partition })];

    /// <summary>A call at the owning level: a partition's operation, or a member's at a parent's level; a change from its write.</summary>
    private OperationContext Here(string what, bool write)
    {
        var context = Running(what);
        var atParent = context.Scope.Parent is not null && context.Principal is IMemberPrincipal and not IParentScopedPrincipal;
        if ((context.Scope.Key is null && !atParent) || context.Scope.Platform || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(MembershipChecks.TenantRolesOutside.Format(context.Descriptor.Name, what == "list the roles" ? what : $"{what} a role",
                context.Scope.Key is null && !atParent ? "outside a partition or a member's operation at a parent's level" : "without declaring a write",
                write ? "define, edit and delete a tenant's roles in a partition's write (IScopedOperation, Effects.Write), or an organization's in a member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"
                    : "list them from an operation in the partition, or a member's at the organization's level; the platform names the organization, ListAsync(parent)"));
        }
        if (write && context.Descriptor.Joins == Join.Invited)
        {
            throw new InvalidOperationException(MembershipChecks.ChangedByJoin.Format(context.Descriptor.Name, $"{what} a role"));
        }
        return context;
    }

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(MembershipChecks.OutsideHandler.Format($"{what} a tenant's role"));
}
