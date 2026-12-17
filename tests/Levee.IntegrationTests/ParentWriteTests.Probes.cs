using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

public readonly record struct OrgProfileId(Guid Value);

/// <summary>An organization's own profile, a row of the parent's its members write at its level.</summary>
public sealed class OrgProfile(OrgProfileId id, string organization, string name) : IAggregateRoot
{
    public OrgProfileId Id { get; private set; } = id;

    public string Organization { get; private set; } = organization;

    public string Name { get; private set; } = name;

    public void Rename(string name) => Name = name;
}

/// <summary>The organizations' profiles, mapped; their projects and notes read and written by SQL.</summary>
internal sealed class OrgRowsDb(DbContextOptions<OrgRowsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<OrgProfile>(e =>
        {
            e.ToTable("org_profiles");
            e.Property(p => p.Id).HasColumnName("id").HasConversion(id => id.Value, value => new OrgProfileId(value));
            e.Property(p => p.Organization).HasColumnName("organization_id");
            e.Property(p => p.Name).HasColumnName("name");
        });
    }
}

[Port]
public interface IOrgRows
{
    Task<OrgProfile?> ProfileAsync(string organization, CancellationToken ct);

    Task<int> ExecuteAsync(string sql, string a, string b, CancellationToken ct);
}

[Adapter]
internal sealed class EfOrgRows(OrgRowsDb db) : IOrgRows
{
    public Task<OrgProfile?> ProfileAsync(string organization, CancellationToken ct) =>
        db.Set<OrgProfile>().SingleOrDefaultAsync(p => p.Organization == organization, ct);

    public Task<int> ExecuteAsync(string sql, string a, string b, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(sql, [a, b], ct);
}

/// <summary>What a write at the organization's level, or a project's, does to the organization's rows by SQL.</summary>
public enum OrgChange
{
    RenameProject,
    MoveProject,
    RekeyProject,
    AddProject,
    RemoveProject,
    AddNote,
    RemoveOrganization,
}

internal static class OrgChanges
{
    public static string Sql(OrgChange change) => change switch
    {
        OrgChange.RenameProject => "update projects set slug = {1} where id = {0}",
        OrgChange.MoveProject => "update projects set organization_id = {1} where id = {0}",
        OrgChange.RekeyProject => "update projects set id = {1} where id = {0}",
        OrgChange.AddProject => "insert into projects (id, organization_id, slug) values ({0}, {1}, {0})",
        OrgChange.RemoveProject => "delete from projects where id = {0} and organization_id <> {1}",
        OrgChange.RemoveOrganization => "delete from orgs where id = {1} and {0} <> ''",
        _ => "insert into org_notes (id, organization_id, text) values (gen_random_uuid(), {1}, {0})",
    };
}

/// <summary>A member's rename of their organization's profile, at its level: their role there grants it.</summary>
[Operation("org_write.rename", "org.rename", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RenameOrgProfile(string Organization, string Name) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class RenameOrgProfileHandler(IOrgRows rows) : IOperationHandler<RenameOrgProfile, string>
{
    public async Task<Result<string>> HandleAsync(RenameOrgProfile operation, OperationContext context, CancellationToken ct)
    {
        var profile = await rows.ProfileAsync(operation.Organization, ct) ?? throw new InvalidOperationException($"{operation.Organization} has no profile.");
        profile.Rename(operation.Name);
        return profile.Name;
    }
}

/// <summary>A change to the organization's rows by SQL, at its level.</summary>
[Operation("org_write.change", "org.rename", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeOrgRows(string Organization, OrgChange Change, string Project, string Value) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ChangeOrgRowsHandler(IOrgRows rows) : IOperationHandler<ChangeOrgRows, int>
{
    public async Task<Result<int>> HandleAsync(ChangeOrgRows operation, OperationContext context, CancellationToken ct) =>
        await rows.ExecuteAsync(OrgChanges.Sql(operation.Change), operation.Project, operation.Value, ct);
}

/// <summary>The same change sent from a project's write, which the organization's rows never are.</summary>
[Operation("org_write.change_from_project", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeOrgRowsFromProject(string Project, string Organization, string Name) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ChangeOrgRowsFromProjectHandler(IOrgRows rows) : IOperationHandler<ChangeOrgRowsFromProject, int>
{
    public async Task<Result<int>> HandleAsync(ChangeOrgRowsFromProject operation, OperationContext context, CancellationToken ct) =>
        await rows.ExecuteAsync("update org_profiles set name = {1} where organization_id = {0}", operation.Organization, operation.Name, ct);
}

/// <summary>An organization's profile's history, read at its level.</summary>
[Operation("org_write.history", "org.read", Level = ScopeLevel.Parent)]
public sealed record OrgProfileHistory(string Organization, Guid Profile) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class OrgProfileHistoryHandler(IAggregateHistory history) : IOperationHandler<OrgProfileHistory, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(OrgProfileHistory operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(new OrgProfileId(operation.Profile), ct)).Select(c => $"{c.Operation}:{c.Subject}").ToList();
}

/// <summary>The same history read from a project under the organization: none of it is the project's.</summary>
[Operation("org_write.history_from_project", "project.read")]
public sealed record OrgProfileHistoryFromProject(string Project, Guid Profile) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class OrgProfileHistoryFromProjectHandler(IAggregateHistory history) : IOperationHandler<OrgProfileHistoryFromProject, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(OrgProfileHistoryFromProject operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(new OrgProfileId(operation.Profile), ct)).Select(c => c.Operation).ToList();
}

/// <summary>A member's write in a project that hands a change of its own project's row to the platform, as a write of its own.</summary>
[Operation("org_write.project_hands_change", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HandChangeToPlatform(string Project, OrgChange Change, string Value) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class HandChangeToPlatformHandler(Dispatcher dispatcher) : IOperationHandler<HandChangeToPlatform, int>
{
    public Task<Result<int>> HandleAsync(HandChangeToPlatform operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new PlatformChangeProject(operation.Project, operation.Change, operation.Value), new SystemPrincipal("ops"), ct);
}

[Operation("org_write.platform_change", "org.create", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformChangeProject(string Project, OrgChange Change, string Value) : IOperation<int>;

internal sealed class PlatformChangeProjectHandler(IOrgRows rows) : IOperationHandler<PlatformChangeProject, int>
{
    public async Task<Result<int>> HandleAsync(PlatformChangeProject operation, OperationContext context, CancellationToken ct) =>
        await rows.ExecuteAsync(OrgChanges.Sql(operation.Change), operation.Project, operation.Value, ct);
}

/// <summary>An invitee's acceptance at the organization's level that also renames its profile: it joins, and writes nothing else.</summary>
[Operation("org_write.join_renaming", "org.join", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record JoinRenaming(string Organization, string Name, bool Flush) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class JoinRenamingHandler(IOrgRows rows, IFlush flush) : IOperationHandler<JoinRenaming, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JoinRenaming operation, OperationContext context, CancellationToken ct)
    {
        var profile = await rows.ProfileAsync(operation.Organization, ct) ?? throw new InvalidOperationException($"{operation.Organization} has no profile.");
        profile.Rename(operation.Name);
        if (operation.Flush)
        {
            // A refused flush caught by the handler still fails the write it was in.
            try
            {
                await flush.FlushAsync(ct);
            }
            catch (InvalidOperationException)
            {
            }
        }
        return Unit.Value;
    }
}
