using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.S3.Tests;

/// <summary>A write of the tenant's, its event the platform sends: what a drain is sent.</summary>
[Operation("s3.note", "member", Summary = "Notes a line in the caller's tenant.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteLine(Guid Id, string Tenant, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class NoteLineHandler : IOperationHandler<NoteLine, Unit>
{
    public Task<Result<Unit>> HandleAsync(NoteLine operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>The app's context: it maps nothing, the audit being Levee's.</summary>
public sealed class LinesDb(DbContextOptions<LinesDb> options) : DbContext(options);

public sealed record Member(string Subject, string Tenant) : Principal(Subject);

[Refuses("access.tenant")]
internal sealed class TenantAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(
        request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("access.tenant", "Not your tenant."));
}

/// <summary>
/// The S3 drain as an app composes it, a consumer of Levee's events module: declared where the app composes, its committed
/// side run by the module's job on the drain's own role, each batch one object in the store.
/// </summary>
public sealed class S3DrainModuleTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly S3EventDrainTests.FakeS3 _store = new();
    private AmazonS3Client _s3 = null!;
    private LeveePostgres _postgres = null!;

    public async ValueTask InitializeAsync()
    {
        var url = await _store.StartAsync();
        _s3 = new AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config
        {
            ServiceURL = url,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
        _postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
            Jobs = true,
            DrainRole = "drain",
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _s3.Dispose();
        await _store.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task A_committed_write_is_drained_by_the_events_module_into_one_object_keyed_by_its_batch()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(_postgres.App));
        builder.Services.AddDbContext<LinesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain("warehouse", EventsFrom.Beginning,
            _ => new S3EventDrain(_s3, "analytics"), d => d.ConnectionString = _postgres.Drain)));
        builder.Services.AddLeveePostgres<LinesDb>();
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(_postgres.Jobs!)).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var tenant = $"t{Guid.CreateVersion7():N}";

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteLine(Guid.CreateVersion7(), tenant, "hello"), new Member("ada", tenant), Ct)).IsSuccess);
        await host.Services.GetRequiredService<DrainEventsWorker>().RunAsync("warehouse", Ct);

        var (key, body) = Assert.Single(_store.Objects);
        Assert.StartsWith("analytics/events/committed/warehouse.committed.", key, StringComparison.Ordinal);
        var line = JsonDocument.Parse(Encoding.UTF8.GetString(body).Split('\n')[0]).RootElement;
        Assert.Equal(("s3.note", tenant), (line.GetProperty("event").GetString(), line.GetProperty("scope").GetString()));
    }
}
