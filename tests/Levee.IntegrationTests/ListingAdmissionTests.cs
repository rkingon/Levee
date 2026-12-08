using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>What a listing admission did as it was asked: what it read, or how its write ended.</summary>
internal sealed class ListingReads
{
    public List<int> Notes { get; } = [];
}

/// <summary>A tenant with no notes is listed nothing: read through the app's own context, in the listing's unit.</summary>
internal sealed class ListsTenantsWithNotes(SampleDbContext db, ListingReads reads) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        var notes = await db.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from notes").SingleAsync(ct);
        reads.Notes.Add(notes);
        return notes > 0 ? operations : [];
    }
}

/// <summary>Writes as it lists: what a listing must never do.</summary>
internal sealed class WritesAsItLists(SampleDbContext db) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("insert into notes (id, tenant, text, created_at) values ({0}, {1}, 'listed', now())",
            [Guid.CreateVersion7(), context.Scope.Key!], ct);
        return operations;
    }
}

/// <summary>Reads its vendor sends as it lists, which only an operation reads.</summary>
internal sealed class ReadsBilledSendsAsItLists(IBilledSends sends) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct) =>
        (await sends.ListAsync(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, ct)).Count > 0 ? [] : operations;
}

/// <summary>A listing's admissions against Postgres, as the least-privilege role: a read in the caller's own scope, and nothing else.</summary>
public sealed class ListingAdmissionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build<TAdmission>()
        where TAdmission : class, IAdmission
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddSingleton<ListingReads>();
        builder.Services.AddScoped<IAdmission, TAdmission>();
        return builder.Build();
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    [Fact]
    public async Task A_listing_admission_reads_the_callers_own_scope_and_hides_what_it_would_refuse()
    {
        using var host = Build<ListsTenantsWithNotes>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, globex) = (NewTenant(), NewTenant());
        var written = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "milk"), new Member($"ada@{acme}", acme), Ct);
        Assert.True(written.IsSuccess, written.Error?.Message);

        var withNotes = await dispatcher.ListedAsync(new ApiKey("key-a", acme), LeveeComposition.Catalog.All, Ct);
        var without = await dispatcher.ListedAsync(new ApiKey("key-g", globex), LeveeComposition.Catalog.All, Ct);

        Assert.NotEmpty(withNotes.Value);
        Assert.Empty(without.Value);
        Assert.Equal([1, 0], host.Services.GetRequiredService<ListingReads>().Notes);
    }

    [Fact]
    public async Task A_listing_admission_that_writes_fails_at_the_database()
    {
        using var host = Build<WritesAsItLists>();
        var acme = NewTenant();

        var listed = await host.Services.GetRequiredService<Dispatcher>().ListedAsync(new ApiKey("key-a", acme), LeveeComposition.Catalog.All, Ct);

        Assert.Equal(LeveeErrors.UndeclaredWrite, listed.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
    }

    [Fact]
    public async Task A_listing_is_no_operation_so_what_reads_only_within_one_fails_it()
    {
        using var host = Build<ReadsBilledSendsAsItLists>();

        var listed = await host.Services.GetRequiredService<Dispatcher>().ListedAsync(new ApiKey("key-a", NewTenant()), LeveeComposition.Catalog.All, Ct);

        Assert.Equal(LeveeErrors.Internal, listed.Error?.Code);
    }
}
