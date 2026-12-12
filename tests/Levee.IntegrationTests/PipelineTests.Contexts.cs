using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Sample.Adapters;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Fact]
    public async Task A_second_context_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddDbContext<SideDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SideDbContext is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    private sealed class SideDbContext(DbContextOptions<SideDbContext> options) : DbContext(options);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DbContext_registered_by_the_app_is_another_context_whichever_side_of_Levees_own_it_is(bool before)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        if (before)
        {
            builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<SampleDbContext>());
        }
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (!before)
        {
            builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<SampleDbContext>());
        }
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("DbContext is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_registered_other_than_scoped_is_refused_since_the_unit_of_work_and_a_module_would_hold_two()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App), ServiceLifetime.Transient);
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext is registered transient", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Levees_own_DbContext_is_the_scopes_context_a_modules_repository_takes()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();
        using var one = host.Services.CreateScope();
        using var other = host.Services.CreateScope();

        var validated = new OneContextValidation(builder.Services, typeof(SampleDbContext), host.Services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Validate(null, new OneContext());

        Assert.Same(one.ServiceProvider.GetRequiredService<SampleDbContext>(), one.ServiceProvider.GetRequiredService<DbContext>());
        Assert.NotSame(one.ServiceProvider.GetRequiredService<DbContext>(), other.ServiceProvider.GetRequiredService<DbContext>());
        Assert.DoesNotContain("is a DbContext besides", validated.FailureMessage ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("own role", null)]
    [InlineData("app role", "IdentityDb connects as app, the app's own role")]
    [InlineData("app entity", "maps Ledger, the app's own (its assembly is built with Levee)")]
    [InlineData("foreign entity", "maps ClientRow, which isn't OpenIddict's")]
    [InlineData("plain AddDbContext", "IdentityDb is a DbContext besides SampleDbContext")]
    [InlineData("interface", "IdentityDb is a DbContext besides SampleDbContext")]
    [InlineData("keyed", "IdentityDb is a DbContext besides SampleDbContext")]
    public async Task A_separate_store_is_registered_one_way_and_connects_as_a_role_of_its_own(string how, string? refusal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        // The fixture's owner stands in for the identity store's own role.
        switch (how)
        {
            case "own role":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "app role":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.App));
                break;
            case "app entity":
                builder.Services.AddLeveeSeparateContext<OwnNamedDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "foreign entity":
                builder.Services.AddLeveeSeparateContext<ForeignDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "plain AddDbContext":
                builder.Services.AddDbContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "interface":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                builder.Services.AddScoped<IIdentityStore, IdentityDb>();
                break;
            default:
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                builder.Services.AddKeyedScoped<IdentityDb>("other");
                break;
        }
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // The fixture's database has Oxbow's queue, which start refuses unless the Host registers Oxbow.
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        if (refusal is null)
        {
            await host.StartAsync(Ct);
            await host.StopAsync(Ct);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));
            Assert.Contains(refusal, refused.Message, StringComparison.Ordinal);
        }
    }

    private interface IIdentityStore;

    // Levee.IdentityStandIn stands in for a library built without Levee, as OpenIddict is.
    [SeparateContext("Levee.IdentityStandIn")]
    private sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options), IIdentityStore
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Levee.IdentityStandIn.ClientRow>(e => e.ToTable("clients", "identity"));
    }

    // The app's own assembly named as the library: an assembly built with Levee is the app's, whatever the attribute says.
    [SeparateContext("Levee.IntegrationTests")]
    private sealed class OwnNamedDb(DbContextOptions<OwnNamedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ledger>(e => e.ToTable("clients", "identity"));
    }

    // Another library's entity: not OpenIddict's, and not the app's either.
    [SeparateContext("OpenIddict")]
    private sealed class ForeignDb(DbContextOptions<ForeignDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Levee.IdentityStandIn.ClientRow>(e => e.ToTable("clients", "identity"));
    }

    [SeparateContext("Levee.IdentityStandIn")]
    private sealed class DirectoryStore(DbContextOptions<DirectoryStore> options) : DbContext(options);

    [Fact]
    public async Task An_extra_unkeyed_registration_of_the_separate_store_is_refused()
    {
        await postgres.ExecuteAsync("create role audit_library login password 'library'");
        var connection = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "audit_library", Password = "library" }.ConnectionString;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeSeparateContext<DirectoryStore>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<DirectoryStore>();
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var stores = scope.ServiceProvider.GetServices<DirectoryStore>().ToArray();
        Assert.Equal(2, stores.Length);
        Assert.NotSame(stores[0], stores[1]);
        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));
        if (failure is null)
        {
            await host.StopAsync(Ct);
        }
        Assert.IsType<OptionsValidationException>(failure);
    }

    [Fact]
    public async Task A_second_context_configured_on_its_own_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<ReportsDb>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("ReportsDb is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    private sealed class ReportsDb : DbContext, IReportsDb;

    private interface IReportsDb;

    [Fact]
    public async Task A_second_context_behind_an_interface_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IReportsDb, ReportsDb>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("ReportsDb is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_the_guard_cant_reach_is_refused_at_start()
    {
        var connection = postgres.App;
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(new OwnConfiguration(connection));
        builder.Services.AddDbContext<SelfConfigured>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SelfConfigured>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SelfConfigured doesn't carry Levee's guard", refused.Message, StringComparison.Ordinal);
    }

    private sealed record OwnConfiguration(string Connection);

    private sealed class SelfConfigured(OwnConfiguration own) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(own.Connection);
    }

    [Fact]
    public async Task A_retrying_strategy_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App, n => n.EnableRetryOnFailure()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("EnableRetryOnFailure", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_interceptor_of_EFs_transactions_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App).AddInterceptors(new AfterCommit()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("AfterCommit, an interceptor of EF's transactions", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_whose_configuration_resolves_a_service_only_async_disposable_starts()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddScoped<OnlyAsyncDisposable>();
        builder.Services.AddDbContext<SampleDbContext>((services, o) =>
        {
            _ = services.GetRequiredService<OnlyAsyncDisposable>();
            o.UseNpgsql(postgres.App);
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // The fixture's database has Oxbow's queue, which start refuses unless the Host registers Oxbow.
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>A scoped service that can only be disposed asynchronously: a synchronous scope refuses to dispose it.</summary>
    private sealed class OnlyAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task An_interceptor_of_EFs_transactions_registered_in_EFs_own_services_is_refused_at_start()
    {
        // EF runs every IInterceptor its own service provider holds, as it runs those in the options; an options extension
        // is how a library puts one there.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o =>
            ((Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsBuilderInfrastructure)o.UseNpgsql(postgres.App)).AddOrUpdateExtension(new Intercepting()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("AfterCommit, an interceptor of EF's transactions", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_on_a_provider_of_EFs_services_the_app_built_is_refused_at_start()
    {
        var ef = new ServiceCollection().AddEntityFrameworkNpgsql().BuildServiceProvider();
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App).UseInternalServiceProvider(ef));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext is configured with UseInternalServiceProvider", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Puts <see cref="AfterCommit"/> in EF's own service provider, as a library's options extension would.</summary>
    private sealed class Intercepting : Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsExtension
    {
        public Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo Info => new About(this);

        public void ApplyServices(IServiceCollection services) =>
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor, AfterCommit>();

        public void Validate(Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions options)
        {
        }

        private sealed class About(Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsExtension extension)
            : Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo(extension)
        {
            public override bool IsDatabaseProvider => false;

            public override string LogFragment => "";

            public override int GetServiceProviderHashCode() => 0;

            public override bool ShouldUseSameServiceProvider(Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo other) => other is About;

            public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
            {
            }
        }
    }

    private sealed class AfterCommit : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor;
}
