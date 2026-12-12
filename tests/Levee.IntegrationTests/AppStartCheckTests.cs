using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An app's own <see cref="IStartCheck"/> runs as Levee's do, by the start-check runner its packages install, on a Host
/// connected as the runtime role: once however many runners there are, refusing the start in Levee's voice, and never on a
/// Host that's built but not started.
/// </summary>
public sealed class AppStartCheckTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Runs
    {
        public int Count;
    }

    private sealed class Counted(Runs runs) : IStartCheck
    {
        public Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref runs.Count);
            return Task.FromResult<IReadOnlyList<StartProblem>>([]);
        }
    }

    private sealed class Refusing : IStartCheck
    {
        public Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StartProblem>>([new("The billing part is composed without its ledger.", "services.AddBillingLedger() in the Composition.")]);
    }

    /// <summary>A database of its own, without Oxbow's tables, as an app that runs no jobs has.</summary>
    private async Task<IHost> BuildAsync(Action<IServiceCollection> checks)
    {
        var app = await postgres.DatabaseAsync($"start_checks_{Guid.CreateVersion7():N}");
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        // Levee.Http's runner beside the unit of work's, as an app with an authorization-code vendor has both.
        builder.Services.AddHostedService<Levee.Http.ProviderStartChecks>();
        builder.Services.AddSingleton<IAccessPolicy, AnonymousAccess>();
        checks(builder.Services);
        return builder.Build();
    }

    [Fact]
    public async Task An_apps_check_runs_once_as_the_Host_starts_and_not_when_its_only_built()
    {
        var runs = new Runs();
        using var host = await BuildAsync(s => s.AddSingleton(runs).AddScoped<IStartCheck, Counted>());

        Assert.Equal(0, runs.Count);
        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Equal(1, runs.Count);
    }

    [Fact]
    public async Task An_apps_check_that_finds_a_problem_refuses_the_start_with_what_s_wrong_and_its_fix()
    {
        using var host = await BuildAsync(s => s.AddScoped<IStartCheck, Refusing>());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Equal("The billing part is composed without its ledger. Fix: services.AddBillingLedger() in the Composition.", refused.Message);
    }
}
