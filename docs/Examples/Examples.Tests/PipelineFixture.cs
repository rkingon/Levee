using Examples.Adapters;
using Examples.Host;
using Levee;
using Levee.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

// begin-snippet: pipeline-fixture
public sealed class PipelineFixture : IAsyncLifetime
{
    public const string Name = "Pipeline";

    private readonly WebApplicationFactory<Entry> _app = new();
    private LeveePostgres? _postgres;

    public WebApplicationFactory<Entry> Host { get; private set; } = null!;

    /// <summary>The owner's connection: what the database holds, past row-level security.</summary>
    public string Owner => _postgres!.Owner;

    public async ValueTask InitializeAsync()
    {
        _postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Migrate = async (owner, ct) =>
            {
                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                await db.Database.MigrateAsync(ct);
            },
            Jobs = true,
        }, TestContext.Current.CancellationToken);
        Host = _app.WithWebHostBuilder(host => host.UseSetting("ConnectionStrings:Postgres", _postgres.App));
        Host.Services.GetRequiredService<LeveeOptions>().RefuseUndeclaredErrors = true;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }
}

[CollectionDefinition(PipelineFixture.Name)]
public sealed class Pipeline : ICollectionFixture<PipelineFixture>;
// end-snippet
