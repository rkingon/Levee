using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A member's drive, by their consent: the grant Levee keeps for the row, which every subscope of its partition shares.</summary>
public sealed class DriveLink : IAggregateRoot
{
    private DriveLink(Guid id, string tenant, OAuthGrant grant)
    {
        Id = id;
        Tenant = tenant;
        Grant = grant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public uint Version { get; private set; }

    public static DriveLink Make(Guid id, string tenant) => new(id, tenant, OAuthGrant.New());

    /// <summary>Two links handed one grant value, as an app's code could: each its own row's grant all the same.</summary>
    public static (DriveLink, DriveLink) Twins(Guid one, Guid other, string tenant)
    {
        var grant = OAuthGrant.New();
        return (new(one, tenant, grant), new(other, tenant, grant));
    }

    public void Regrant() => Grant = OAuthGrant.New();
}

internal sealed class DriveLinksDb(DbContextOptions<DriveLinksDb> options) : DbContext(options)
{
    public const string Table = "drive_links";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, grant_id uuid not null);
        {LeveeSchema.PartitionIsolation(Table, "tenant")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<DriveLink>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Grant).HasColumnName("grant_id");
        });
    }
}

/// <summary>The links, as the handlers reach them: an interface, so no second context joins every other test's host.</summary>
internal interface IDriveLinks
{
    IQueryable<DriveLink> Links { get; }

    void Add(DriveLink link);

    void Remove(DriveLink link);
}

internal sealed class EfDriveLinks(DriveLinksDb db) : IDriveLinks
{
    public IQueryable<DriveLink> Links => db.Set<DriveLink>();

    public void Add(DriveLink link) => db.Add(link);

    public void Remove(DriveLink link) => db.Remove(link);
}

[Provider("link_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LinkDriveApi(ProviderClient<LinkDriveApi> drive)
{
    [ProviderAction("files.count", Acts.Reads)]
    public Task<Result<LinkFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<LinkFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal sealed record LinkFiles(int Count);

/// <summary>Another vendor the same link consents to: one grant, a provider's tokens each.</summary>
[Provider("link_photos", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LinkPhotosApi(ProviderClient<LinkPhotosApi> photos)
{
    [ProviderAction("albums.count", Acts.Reads)]
    public Task<Result<LinkFiles>> AlbumsAsync(OAuthGrant grant, CancellationToken ct) =>
        photos.SendAsync<LinkFiles>(ProviderRequest.Get("albums").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal sealed record LinkDriveSettings(Uri TokenUrl);

/// <summary>Where a test holds a handler between its load and its send, by the link's id.</summary>
internal static class LinkGates
{
    public static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Loaded, TaskCompletionSource Go)> Held = new();
}

[Operation("probe.link_make", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MakeLink(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.link_consent", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ConsentLink(Guid Id, string Tenant, [property: Secret] string Code, bool Photos = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.link_make_and_consent", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record MakeAndConsentLink(Guid Id, string Tenant, [property: Secret] string Code) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.link_files", "member")]
public sealed record CountLinkFiles(Guid Id, string Tenant, bool Untracked = false) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.link_twins", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MakeTwinLinks(Guid One, Guid Other, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Disconnects one link's grant, at both providers, and removes the other link.</summary>
[Operation("probe.link_remove_twin", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RemoveTwin(Guid Disconnected, Guid Removed, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Disconnects the link's grant, then replaces it or removes the row as asked; refused after, to roll it all back.</summary>
[Operation("probe.link_disconnect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record DisconnectLink(Guid Id, string Tenant, bool Disconnect = true, bool Regrant = false, bool Remove = false, bool Refuse = false, bool Photos = false)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The platform's removal of a link, which disconnects nothing: no grant is the platform's to reach.</summary>
[Operation("probe.link_purge", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record PurgeLink(Guid Id) : IOperation<Unit>;

internal sealed class PurgeLinkHandler(IDriveLinks links) : IOperationHandler<PurgeLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PurgeLink operation, OperationContext context, CancellationToken ct)
    {
        links.Remove(await links.Links.SingleAsync(l => l.Id == operation.Id, ct));
        return Unit.Value;
    }
}

internal sealed class MakeLinkHandler(IDriveLinks links) : IOperationHandler<MakeLink, Unit>
{
    public Task<Result<Unit>> HandleAsync(MakeLink operation, OperationContext context, CancellationToken ct)
    {
        links.Add(DriveLink.Make(operation.Id, context.Scope.Partition!));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class MakeTwinLinksHandler(IDriveLinks links) : IOperationHandler<MakeTwinLinks, Unit>
{
    public Task<Result<Unit>> HandleAsync(MakeTwinLinks operation, OperationContext context, CancellationToken ct)
    {
        var (one, other) = DriveLink.Twins(operation.One, operation.Other, context.Scope.Partition!);
        links.Add(one);
        links.Add(other);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class RemoveTwinHandler(IDriveLinks links, AuthorizationCode<LinkDriveApi> consents, AuthorizationCode<LinkPhotosApi> photos)
    : IOperationHandler<RemoveTwin, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemoveTwin operation, OperationContext context, CancellationToken ct)
    {
        var disconnected = await links.Links.SingleAsync(l => l.Id == operation.Disconnected, ct);
        var removed = await links.Links.SingleAsync(l => l.Id == operation.Removed, ct);
        await consents.DisconnectAsync(disconnected.Grant, ct);
        await photos.DisconnectAsync(disconnected.Grant, ct);
        links.Remove(removed);
        return Unit.Value;
    }
}

internal sealed class ConsentLinkHandler(IDriveLinks links, AuthorizationCode<LinkDriveApi> consents, AuthorizationCode<LinkPhotosApi> photos)
    : IOperationHandler<ConsentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConsentLink operation, OperationContext context, CancellationToken ct)
    {
        var grant = (await links.Links.SingleAsync(l => l.Id == operation.Id, ct)).Grant;
        if (LinkGates.Held.TryGetValue(operation.Id, out var gate))
        {
            gate.Loaded.TrySetResult();
            await gate.Go.Task;
        }
        return operation.Photos ? await photos.ConsentAsync(grant, operation.Code, ct) : await consents.ConsentAsync(grant, operation.Code, ct);
    }
}

internal sealed class MakeAndConsentLinkHandler(IDriveLinks links, IFlush flush, AuthorizationCode<LinkDriveApi> consents) : IOperationHandler<MakeAndConsentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MakeAndConsentLink operation, OperationContext context, CancellationToken ct)
    {
        links.Add(DriveLink.Make(operation.Id, context.Scope.Partition!));
        await flush.FlushAsync(ct);
        var reloaded = await links.Links.AsNoTracking().SingleAsync(l => l.Id == operation.Id, ct);
        return await consents.ConsentAsync(reloaded.Grant, operation.Code, ct);
    }
}

internal sealed class CountLinkFilesHandler(IDriveLinks links, LinkDriveApi drive) : IOperationHandler<CountLinkFiles, int>
{
    public async Task<Result<int>> HandleAsync(CountLinkFiles operation, OperationContext context, CancellationToken ct)
    {
        var link = operation.Untracked
            ? await links.Links.AsNoTracking().SingleAsync(l => l.Id == operation.Id, ct)
            : await links.Links.SingleAsync(l => l.Id == operation.Id, ct);
        if (LinkGates.Held.TryGetValue(operation.Id, out var gate))
        {
            gate.Loaded.TrySetResult();
            await gate.Go.Task;
        }
        return (await drive.FilesAsync(link.Grant, ct)).Map(f => f.Count);
    }
}

internal sealed class DisconnectLinkHandler(IDriveLinks links, AuthorizationCode<LinkDriveApi> consents, AuthorizationCode<LinkPhotosApi> photos)
    : IOperationHandler<DisconnectLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DisconnectLink operation, OperationContext context, CancellationToken ct)
    {
        var link = await links.Links.SingleAsync(l => l.Id == operation.Id, ct);
        if (operation.Disconnect)
        {
            await consents.DisconnectAsync(link.Grant, ct);
        }
        if (operation.Photos)
        {
            await photos.DisconnectAsync(link.Grant, ct);
        }
        if (operation.Regrant)
        {
            link.Regrant();
        }
        if (operation.Remove)
        {
            links.Remove(link);
        }
        return operation.Refuse ? Error.Conflict("probe.refused", "Refused after the disconnect, so it rolls back.") : Unit.Value;
    }
}

/// <summary>
/// A wire both nodes share: what each request was sent, answered by the test's function, which may hold an answer or act
/// between a request and its answer.
/// </summary>
internal sealed class SharedWire(Func<HttpRequestMessage, string, Task<HttpResponseMessage>> answer) : HttpMessageHandler, IFakedEndpointWire
{
    public ConcurrentQueue<(string? Authorization, string Body)> Sent { get; } = new();

    public Func<HttpRequestMessage, string, Task<HttpResponseMessage>> Answer { get; set; } = answer;

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Token(string access, string refresh, int expiresIn = 3600) =>
        Json(HttpStatusCode.OK, $$"""{"access_token":"{{access}}","token_type":"bearer","expires_in":{{expiresIn}},"refresh_token":"{{refresh}}"}""");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Enqueue((request.Headers.Authorization?.ToString(), body));
        return await Answer(request, body);
    }
}
