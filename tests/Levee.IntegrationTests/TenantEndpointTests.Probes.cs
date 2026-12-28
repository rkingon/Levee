using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A tenant's signing secret, as the platform issued it to the tenant.</summary>
[Credential]
public sealed partial record HookSecret([property: Secret] string Secret);

/// <summary>Where a tenant has the platform send its events, and the secrets each send is signed by, held to it.</summary>
public sealed class HookConnection : IAggregateRoot
{
    private HookConnection(Guid id, string tenant)
    {
        Id = id;
        Tenant = tenant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public TenantEndpoint? Endpoint { get; private set; }

    public Sealed<HookSecret>? SecretA { get; private set; }

    public Sealed<HookSecret>? SecretB { get; private set; }

    public uint Version { get; private set; }

    public static HookConnection Connect(Guid id, string tenant) => new(id, tenant);

    public void PointTo(TenantEndpoint endpoint) => Endpoint = endpoint;

    public void Sign(HookSecret secret) => SecretA = Sealed.Of(secret);

    public void Rotate(HookSecret secret) => SecretB = Sealed.Of(secret);
}

internal sealed class HookConnectionsDb(DbContextOptions<HookConnectionsDb> options) : DbContext(options)
{
    public const string Table = "hook_connections";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, endpoint text, secret_a bytea, secret_b bytea);
        {LeveeSchema.Isolation(Table, "tenant")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<HookConnection>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Endpoint).HasColumnName("endpoint");
            e.Property(c => c.SecretA).HasColumnName("secret_a");
            e.Property(c => c.SecretB).HasColumnName("secret_b");
        });
    }
}

/// <summary>The connections as the handlers reach them: an interface, so no other test's host gets a second context.</summary>
internal interface IHookConnections
{
    Task<HookConnection?> FindAsync(Guid id, bool tracked, CancellationToken ct);

    void Add(HookConnection connection);
}

internal sealed class EfHookConnections(HookConnectionsDb db) : IHookConnections
{
    public Task<HookConnection?> FindAsync(Guid id, bool tracked, CancellationToken ct) =>
        (tracked ? db.Set<HookConnection>() : db.Set<HookConnection>().AsNoTracking()).SingleOrDefaultAsync(c => c.Id == id, ct);

    public void Add(HookConnection connection) => db.Add(connection);
}

public sealed record HookEvent(string Kind);

/// <summary>A tenant's endpoint, sent the app's events: each send to the endpoint its connection points to.</summary>
[Provider("tenant_hooks")]
internal sealed class HookApi(ProviderClient<HookApi> hooks)
{
    [ProviderAction("deliver", Acts.ByKey, KeyHeader = "webhook-id")]
    public Task<Result<Unit>> DeliverAsync(TenantEndpoint endpoint, HookEvent body, string key, ProviderCredential? credential, CancellationToken ct)
    {
        var request = ProviderRequest.Post(endpoint, body).WithIdempotencyKey(key);
        return hooks.SendAsync<Unit>(credential is null ? request : request.WithCredential(credential), ct);
    }

    [ProviderAction("deliver.stamped", Acts.ByKey, KeyHeader = "webhook-timestamp")]
    public Task<Result<Unit>> DeliverStampedAsync(TenantEndpoint endpoint, string key, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync<Unit>(ProviderRequest.Post(endpoint, new HookEvent("stamped")).WithIdempotencyKey(key).WithCredential(credential), ct);

    /// <summary>Done once by Levee's marker: the endpoint takes no key, and its read here can't tell, so it's never sent again.</summary>
    [ProviderAction("deliver.once", Acts.Once)]
    public Task<Result<Unit>> DeliverOnceAsync(TenantEndpoint endpoint, string key, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync<Unit>(ProviderRequest.Post(endpoint, new HookEvent("once")).WithIdempotencyKey(key).WithCredential(credential),
            _ => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct);

    /// <summary>Billed: a tenant's endpoint the platform pays for, each send recorded naming its origin.</summary>
    [ProviderAction("deliver.billed", Acts.Reads, Billed = true, SendIdHeader = "x-send-id")]
    public Task<Result<Unit>> DeliverBilledAsync(TenantEndpoint endpoint, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync<Unit>(ProviderRequest.Get(endpoint).WithCredential(credential), ct);

    /// <summary>A removal the endpoint takes as a DELETE naming what it removes in its body, signed over that body.</summary>
    [ProviderAction("unhook", Acts.ByKey, KeyHeader = "webhook-id")]
    public Task<Result<Unit>> UnhookAsync(TenantEndpoint endpoint, string key, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync<Unit>(ProviderRequest.Delete(endpoint, new HookEvent("removed")).WithIdempotencyKey(key).WithCredential(credential), ct);

    [ProviderAction("ping", Acts.Reads)]
    public Task<Result<Unit>> PingAsync(TenantEndpoint endpoint, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync<Unit>(ProviderRequest.Get(endpoint).WithCredential(credential), ct);

    /// <summary>A tenant's export, a document that's no record: read as its bytes, the endpoint taking no handler to rewrite it.</summary>
    [ProviderAction("export", Acts.Reads)]
    public Task<Result<byte[]>> ExportAsync(TenantEndpoint endpoint, ProviderCredential credential, CancellationToken ct) =>
        hooks.SendAsync(ProviderRequest.Get(endpoint).WithHeader("Accept", "application/pdf").WithCredential(credential), reply => reply.Bytes("application/pdf"), ct);
}

/// <summary>A vendor at its own address, which a credential held to a tenant's endpoint never reaches.</summary>
[Provider("hook_vendor")]
internal sealed class HookVendorApi(ProviderClient<HookVendorApi> vendor)
{
    [ProviderAction("look", Acts.Reads)]
    public Task<Result<Unit>> LookAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Get("look").WithCredential(credential), ct);

    [ProviderAction("notify", Acts.ByKey)]
    public Task<Result<Unit>> NotifyAsync(string key, ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notify").WithIdempotencyKey(key).WithCredential(credential), ct);

    [ProviderAction("look.exchanged", Acts.Reads)]
    public Task<Result<Unit>> LookExchangedAsync(ProviderCredentialExchange exchange, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Get("look").WithCredential(exchange), ct);
}

[Operation("probe.hook_connect", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectHook(Guid Id, string Tenant, [property: Secret] string? Url, [property: Secret] string? Secret = null, bool Rotation = false,
    bool DeliverNow = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectHookHandler(IHookConnections connections, IFlush flush, HookApi hooks) : IOperationHandler<ConnectHook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectHook operation, OperationContext context, CancellationToken ct)
    {
        var connection = await connections.FindAsync(operation.Id, tracked: true, ct);
        if (connection is null)
        {
            connection = HookConnection.Connect(operation.Id, operation.Tenant);
            connections.Add(connection);
        }
        if (operation.Url is { } url)
        {
            var endpoint = TenantEndpoint.Of(url);
            if (!endpoint.IsSuccess)
            {
                return endpoint.Error;
            }
            connection.PointTo(endpoint.Value);
        }
        if (operation.Secret is { } secret)
        {
            if (operation.Rotation)
            {
                connection.Rotate(new HookSecret(secret));
            }
            else
            {
                connection.Sign(new HookSecret(secret));
            }
        }
        if (!operation.DeliverNow)
        {
            return Unit.Value;
        }
        await flush.FlushAsync(ct);
        return await hooks.DeliverAsync(connection.Endpoint!, new("now"), "now", null, ct);
    }
}

/// <summary>How a delivery is authenticated, each a shape a test proves holds or is refused.</summary>
public enum HookSigning
{
    BySecret,
    Bare,
    Bearer,
    Text,
    OtherRow,
    Untracked,
    ToVendor,
    HostHeader,
    Stamped,
    VendorSigned,
    VendorExchangeUnset,
    Once,
    Billed,
    Unhook,
}

[Operation("probe.hook_deliver", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliverHook(Guid Id, string Tenant, string Key, HookSigning Signing = HookSigning.BySecret, Guid? Other = null)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class DeliverHookHandler(IHookConnections connections, HookApi hooks, HookVendorApi vendor) : IOperationHandler<DeliverHook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeliverHook operation, OperationContext context, CancellationToken ct)
    {
        var connection = (await connections.FindAsync(operation.Id, tracked: operation.Signing != HookSigning.Untracked, ct))!;
        switch (operation.Signing)
        {
            case HookSigning.VendorSigned:
                return await vendor.NotifyAsync(operation.Key, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
            case HookSigning.VendorExchangeUnset:
                return await vendor.LookExchangedAsync((_, _) =>
                    Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Signed(new Sealed<HookSecret>?[] { null }, s => s.Secret))), ct);
            case HookSigning.Once:
                return await hooks.DeliverOnceAsync(connection.Endpoint!, operation.Key, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
            case HookSigning.Billed:
                return await hooks.DeliverBilledAsync(connection.Endpoint!, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
            case HookSigning.Unhook:
                return await hooks.UnhookAsync(connection.Endpoint!, operation.Key, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
            case HookSigning.Stamped:
                return await hooks.DeliverStampedAsync(connection.Endpoint!, operation.Key, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
        }
        var endpoint = connection.Endpoint!;
        var signed = ProviderCredential.Signed([connection.SecretA, connection.SecretB], s => s.Secret);
        var credential = operation.Signing switch
        {
            HookSigning.BySecret or HookSigning.Untracked => signed,
            HookSigning.Bare => null,
            HookSigning.Bearer => ProviderCredential.Bearer(connection.SecretA!, s => s.Secret),
            HookSigning.HostHeader => ProviderCredential.Headers(connection.SecretA!, ("Host", s => s.Secret), ("X-Hook-Key", s => s.Secret)),
            HookSigning.Text => ProviderCredential.Bearer(operation.Id.ToString(), "a token of the platform's"),
            HookSigning.OtherRow => ProviderCredential.Signed([(await connections.FindAsync(operation.Other!.Value, tracked: true, ct))!.SecretA], s => s.Secret),
            _ => null,
        };
        if (operation.Signing == HookSigning.ToVendor)
        {
            return await vendor.LookAsync(ProviderCredential.Bearer(connection.SecretA!, s => s.Secret), ct);
        }
        return await hooks.DeliverAsync(endpoint, new("created"), operation.Key, credential, ct);
    }
}

[Operation("probe.hook_ping", "member")]
public sealed record PingHook(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PingHookHandler(IHookConnections connections, HookApi hooks) : IOperationHandler<PingHook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PingHook operation, OperationContext context, CancellationToken ct)
    {
        var connection = (await connections.FindAsync(operation.Id, tracked: false, ct))!;
        return await hooks.PingAsync(connection.Endpoint!, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
    }
}

[Operation("probe.hook_export", "member")]
public sealed record ExportHook(Guid Id, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ExportHookHandler(IHookConnections connections, HookApi hooks) : IOperationHandler<ExportHook, int>
{
    public async Task<Result<int>> HandleAsync(ExportHook operation, OperationContext context, CancellationToken ct)
    {
        var connection = (await connections.FindAsync(operation.Id, tracked: false, ct))!;
        var export = await hooks.ExportAsync(connection.Endpoint!, ProviderCredential.Signed([connection.SecretA], s => s.Secret), ct);
        return export.Map(bytes => bytes.Length);
    }
}

/// <summary>A handler of a vendor's that rewrites a signed send's id, which the tenant would take as another delivery.</summary>
internal sealed class RewritesWebhookId : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove("webhook-id");
        request.Headers.TryAddWithoutValidation("webhook-id", "another");
        return base.SendAsync(request, cancellationToken);
    }
}
