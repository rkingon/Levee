namespace Levee.IntegrationTests;

[Operation("org_admin.directory", "org.platform", Platform = true)]
public sealed record PlatformDirectory(string? After, int Limit) : IOperation<IReadOnlyList<string>>;

/// <summary>Each parent listed as <c>parent:members:owners:partitions:pending</c>, then <c>next:</c> and the key to list past.</summary>
internal sealed class PlatformDirectoryHandler(IMemberships memberships) : IOperationHandler<PlatformDirectory, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlatformDirectory operation, OperationContext context, CancellationToken ct)
    {
        var page = await memberships.ParentsAsync(operation.After, operation.Limit, ct);
        return Result<IReadOnlyList<string>>.Success([
            .. page.Parents.Select(p => $"{p.Parent}:{p.Members}:{string.Join('|', p.Owners)}:{p.Partitions}:{p.PendingInvitations?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}"),
            $"next:{page.Next}"]);
    }
}

[Operation("org_admin.directory_outside", "project.read")]
public sealed record DirectoryOutside(string Project) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class DirectoryOutsideHandler(IMemberships memberships) : IOperationHandler<DirectoryOutside, string>
{
    public Task<Result<string>> HandleAsync(DirectoryOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => memberships.ParentsAsync(null, 10, ct));
}

/// <summary>The directory as a Host composing no invitations lists it: Levee's memberships alone, through the same port.</summary>
[Operation("org_admin.directory_uninvited", "org.platform", Platform = true)]
public sealed record PlatformDirectoryUninvited : IOperation<IReadOnlyList<string>>;

internal sealed class PlatformDirectoryUninvitedHandler(Microsoft.EntityFrameworkCore.DbContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog, ComposedModules composed)
    : IOperationHandler<PlatformDirectoryUninvited, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlatformDirectoryUninvited operation, OperationContext context, CancellationToken ct)
    {
        var bare = new Levee.EntityFrameworkCore.PostgresMemberships<Microsoft.EntityFrameworkCore.DbContext>(db, current, options, catalog,
            new ComposedModules(composed.All.Where(m => m is not Levee.Invitations.InvitationsModule)));
        var page = await bare.ParentsAsync(null, 100, ct);
        return Result<IReadOnlyList<string>>.Success([
            .. page.Parents.Select(p => $"{p.Parent}:{p.Members}:{string.Join('|', p.Owners)}:{p.Partitions}:{p.PendingInvitations?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}"),
            $"next:{page.Next}"]);
    }
}
