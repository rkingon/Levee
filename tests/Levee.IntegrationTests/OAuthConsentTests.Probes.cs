using System.Text.Json.Serialization;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A connection at a vendor, by consent: a member's (<see cref="Member"/>), the tenant's (none), or an agent's (<see cref="Holder"/>).</summary>
public sealed class VendorLink : IAggregateRoot
{
    private VendorLink(Guid id, string tenant, string? member, string? holder)
    {
        Id = id;
        Tenant = tenant;
        Member = member;
        Holder = holder;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string? Member { get; private set; }

    public string? Holder { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public uint Version { get; private set; }

    public static VendorLink Make(Guid id, string tenant, string? member, string? holder) => new(id, tenant, member, holder);
}

internal sealed class VendorLinksDb(DbContextOptions<VendorLinksDb> options) : DbContext(options)
{
    public const string Table = "vendor_links";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, member text, holder text, grant_id uuid not null);
        {LeveeSchema.Isolation(Table, "tenant")}
        {LeveeSchema.HolderIsolation(Table, "holder")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<VendorLink>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Member).HasColumnName("member");
            e.Property(c => c.Holder).HasColumnName("holder");
            e.Property(c => c.Grant).HasColumnName("grant_id");
            e.HasScopeIsolation(c => c.Tenant);
            e.HasScopeHolderIsolation(c => c.Holder);
        });
    }
}

internal interface IVendorLinks
{
    IQueryable<VendorLink> Links { get; }

    void Add(VendorLink link);
}

internal sealed class EfVendorLinks(VendorLinksDb db) : IVendorLinks
{
    public IQueryable<VendorLink> Links => db.Set<VendorLink>();

    public void Add(VendorLink link) => db.Add(link);
}

[Provider("consent_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class ConsentDriveApi(ProviderClient<ConsentDriveApi> drive)
{
    [ProviderAction("files.count", Acts.Reads)]
    public Task<Result<LinkFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<LinkFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}

/// <summary>A member's own connection, made the first time and begun.</summary>
[Operation("probe.consent_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.unknown_link"])]
public sealed record ConnectConsentLink(Guid Id, string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The tenant's own connection (a workspace's install), begun by whoever its access word admits.</summary>
[Operation("probe.consent_install", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.unknown_link"])]
public sealed record InstallConsentLink(Guid Id, string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A member's connection begun again, held open after its begin until the test lets it send to the vendor.</summary>
[Operation("probe.consent_connect_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.unknown_link"])]
public sealed record ConnectHeldVendorLink(Guid Id, string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Where a test holds a begin's handler, its transaction open, by the link's id.</summary>
internal static class BeginGates
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (TaskCompletionSource Begun, TaskCompletionSource Go)> Held = new();
}

internal sealed class ConnectHeldVendorLinkHandler(IVendorLinks links, AuthorizationCode<ConsentDriveApi> consents, ConsentDriveApi drive)
    : IOperationHandler<ConnectHeldVendorLink, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectHeldVendorLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            return Error.NotFound("probe.unknown_link", "No such link.");
        }
        var begun = await consents.BeginAsync(link.Grant, ct);
        var (held, go) = BeginGates.Held[operation.Id];
        held.TrySetResult();
        await go.Task;
        // A send after the begin, in its handler: the grant's lock taken beside, never waiting on a finish that waits on this begin.
        _ = await drive.FilesAsync(link.Grant, ct);
        return begun;
    }
}

[Operation("probe.consent_finish", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record FinishConsentLink(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;
}

[Operation("probe.consent_files", "member", Errors = ["probe.unknown_link"])]
public sealed record CountConsentLinkFiles(Guid Id, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.consent_disconnect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.unknown_link"])]
public sealed record DisconnectConsentLink(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectConsentLinkHandler(IVendorLinks links, IFlush flush, AuthorizationCode<ConsentDriveApi> consents)
    : IOperationHandler<ConnectConsentLink, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectConsentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            links.Add(link = VendorLink.Make(operation.Id, operation.Tenant, context.Principal.Subject, context.Scope.Holder));
            await flush.FlushAsync(ct);
        }
        return link.Member == context.Principal.Subject ? await consents.BeginAsync(link.Grant, ct) : Error.NotFound("probe.unknown_link", "No such link of yours.");
    }
}

internal sealed class InstallConsentLinkHandler(IVendorLinks links, IFlush flush, AuthorizationCode<ConsentDriveApi> consents)
    : IOperationHandler<InstallConsentLink, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(InstallConsentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            links.Add(link = VendorLink.Make(operation.Id, operation.Tenant, member: null, holder: null));
            await flush.FlushAsync(ct);
        }
        return link.Member is null ? await consents.BeginAsync(link.Grant, ct) : Error.NotFound("probe.unknown_link", "No such install.");
    }
}

internal sealed class FinishConsentLinkHandler(AuthorizationCode<ConsentDriveApi> consents) : IOperationHandler<FinishConsentLink, Unit>
{
    public Task<Result<Unit>> HandleAsync(FinishConsentLink operation, OperationContext context, CancellationToken ct) => consents.FinishAsync(operation.Callback, ct);
}

internal sealed class CountConsentLinkFilesHandler(IVendorLinks links, ConsentDriveApi drive) : IOperationHandler<CountConsentLinkFiles, int>
{
    public async Task<Result<int>> HandleAsync(CountConsentLinkFiles operation, OperationContext context, CancellationToken ct) =>
        await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is { } link
            ? (await drive.FilesAsync(link.Grant, ct)).Map(f => f.Count)
            : Error.NotFound("probe.unknown_link", "No such link.");
}

internal sealed class DisconnectConsentLinkHandler(IVendorLinks links, AuthorizationCode<ConsentDriveApi> consents) : IOperationHandler<DisconnectConsentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DisconnectConsentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            return Error.NotFound("probe.unknown_link", "No such link.");
        }
        await consents.DisconnectAsync(link.Grant, ct);
        return Unit.Value;
    }
}

/// <summary>
/// A member in their tenant, and an agent there; the word <c>admin</c> only to a member whose subject says so
/// (<c>admin-ada@acme</c>), where a real app would look their role up.
/// </summary>
[Refuses("access.tenant")]
internal sealed class ConsentAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Principal switch
    {
        Member m when request.Scope.Key == m.Tenant && (request.Operation.Access != "admin" || m.Subject.StartsWith("admin-", StringComparison.Ordinal)) => null,
        TenantAgent a when request.Scope.Key == a.Tenant && request.Operation.Access == "member" => null,
        _ => Error.Forbidden("access.tenant", "Not yours."),
    });
}
