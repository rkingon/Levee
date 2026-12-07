using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>A person, as Levee.Identity asks after their memberships before any operation of theirs runs.</summary>
    private sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;

    /// <summary>
    /// <paramref name="subject"/>'s role in <paramref name="partition"/>, read as their own unit opens there; null when they're no
    /// member of it. A failure to read is thrown, never answered as no membership.
    /// </summary>
    internal async Task<string?> MemberRoleAsync(string subject, string partition, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, "a member's role");
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        IUnitOfWork unit;
        try
        {
            unit = await factory.BeginAsync(new WorkScope(partition, ReadOnly: true), new Member(subject), Unwitnessed.Instance, ct);
        }
        catch (Exception e) when (factory.Classify(e) is { Code: LeveeErrors.NotAMember })
        {
            return null;
        }
        await using (unit)
        {
            return unit.MemberRole;
        }
    }

    /// <summary><paramref name="subject"/>'s partitions, each with their role, read as their own unscoped unit.</summary>
    internal Task<IReadOnlyList<Membership>> MemberPartitionsAsync(string subject, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's partitions",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().MineAsync(token), ct);

    /// <summary>What the access words <paramref name="role"/> grants are, as the roles declare them.</summary>
    internal IReadOnlySet<string> Grants(string role) => options.Roles.GrantsOf(role);

    /// <summary>The access words some operation of the catalog declares.</summary>
    internal bool Declares(string access) => catalog.All.Any(o => o.Access == access);

    /// <summary>The operations' summaries for an access word, for a page that asks a person to consent to it.</summary>
    internal IReadOnlyList<string> Summaries(string access) =>
        [.. catalog.All.Where(o => o.Access == access && !o.Internal).Select(o => string.IsNullOrWhiteSpace(o.Summary) ? o.Name : o.Summary)];
}

/// <summary>A person's own partitions, read in their unscoped unit (Levee's functions alone): the store's.</summary>
internal interface IMemberPartitions
{
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);
}
