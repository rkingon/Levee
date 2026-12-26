namespace Levee.IntegrationTests;

/// <summary>A probe's roles on its wire, comma-separated in the order Levee shows them; null for none.</summary>
internal static class RoleText
{
    public static string? Of(IEnumerable<MembershipRole>? roles) => roles?.Any() == true ? string.Join(",", roles) : null;

    public static MembershipRole[] Parse(string roles) => [.. roles.Split(',').Select(r => (MembershipRole)r)];
}
