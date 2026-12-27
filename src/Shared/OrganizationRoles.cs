using Levee.Admin;

namespace Levee;

/// <summary>Levee's administration's roles on the wire (<see cref="OrganizationRole"/>) as Levee's ports take them, and back.</summary>
internal static class OrganizationRoles
{
    public static OrganizationRole Listed(MembershipRole role) => role switch
    {
        DeclaredRole declared => new DeclaredOrganizationRole(declared.Name),
        TenantRole tenant => new TenantOrganizationRole(tenant.Id),
        _ => throw new InvalidOperationException($"No organization role on the wire carries a {role.GetType().Name}."),
    };

    /// <summary>
    /// The roles a request names, refused <see cref="LeveeErrors.InvalidInput"/> where it names none, a role of no kind it knows
    /// (a wire's list can carry a null its type says it can't), or a declared one no declaration names: whether a tenant's is
    /// one the organization defined is the port's to answer.
    /// </summary>
    public static Result<MembershipRole[]> Requested(IReadOnlyList<OrganizationRole>? roles, LeveeOptions options)
    {
        if (roles is null || roles.Count == 0)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "A member holds at least one role: revoke the membership to take every role away.");
        }
        var asked = new List<MembershipRole>();
        foreach (var role in roles)
        {
            if (role is TenantOrganizationRole tenant)
            {
                if (tenant.Id == Guid.Empty)
                {
                    return Error.Validation(LeveeErrors.InvalidInput, "A role the organization defined is named by its id, never the empty one.");
                }
                asked.Add(new TenantRole(tenant.Id));
                continue;
            }
            if (role is not DeclaredOrganizationRole { Name: { } name } || string.IsNullOrWhiteSpace(name))
            {
                return Error.Validation(LeveeErrors.InvalidInput, $"A role is one the app declares, named: one of {string.Join(", ", options.Roles.Names)}.");
            }
            if (!options.Roles.Declares(name))
            {
                return Error.Validation(LeveeErrors.InvalidInput, $"'{name}' is no role: one of {string.Join(", ", options.Roles.Names)}.");
            }
            asked.Add(new DeclaredRole(name));
        }
        return asked.ToArray();
    }
}
