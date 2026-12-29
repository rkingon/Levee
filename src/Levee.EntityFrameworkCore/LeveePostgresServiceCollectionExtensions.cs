using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Levee.EntityFrameworkCore;

public static class LeveePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Each operation's unit of work is the scoped <typeparamref name="TContext"/> and a transaction on it: read-only if the
    /// operation declares only reads, with its scope in <c>levee.scope</c> and <c>levee.platform</c> for row-level security,
    /// both local to the transaction. The context must connect as a role that owns nothing and doesn't bypass RLS.
    /// </summary>
    public static IServiceCollection AddLeveePostgres<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        return Add<TContext>(services, listen: null);
    }

    /// <summary>
    /// As <see cref="AddLeveePostgres{TContext}(IServiceCollection)"/>, with the change signals listened for on
    /// <paramref name="listen"/>'s connection instead of the context's own: where the app's login goes through a pooler in
    /// transaction mode (<c>Postgres:Logins:&lt;login&gt;:PoolMode</c>), which hands a backend to another client between
    /// transactions and the LISTEN with it.
    /// </summary>
    /// <param name="listen">A data source reaching Postgres itself, the same database the context's does
    /// (<c>LeveeDataSource.Create(configuration, environment, "listen")</c>, a login of its own in the settings): made once,
    /// disposed with the Host. Signals are still sent in each operation's transaction, on the context's.</param>
    public static IServiceCollection AddLeveePostgres<TContext>(this IServiceCollection services, Func<IServiceProvider, NpgsqlDataSource> listen)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(listen);
        return Add<TContext>(services, listen);
    }

    private static IServiceCollection Add<TContext>(IServiceCollection services, Func<IServiceProvider, NpgsqlDataSource>? listen)
        where TContext : DbContext
    {
        services.AddScoped<IUnitOfWorkFactory, PostgresUnitOfWorkFactory<TContext>>();
        services.TryAddSingleton<IsolationChecked>();
        services.AddScoped<IFlush, EfFlush<TContext>>();
        services.AddScoped<AmbientTransaction>();
        services.AddScoped<IAmbientTransaction>(provider => provider.GetRequiredService<AmbientTransaction>());
        services.AddSingleton<SignalHub<TContext>>();
        services.AddScoped<IChangeSignals, PostgresSignals<TContext>>();
        if (listen is not null)
        {
            services.AddKeyedSingleton(SignalListener.DataSource, (sp, _) => listen(sp));
            HeldConnection.Add(services, new HeldConnection(SignalListener.DataSource, $"{typeof(TContext).Name}'s signal listener",
                sp => sp.GetRequiredKeyedService<NpgsqlDataSource>(SignalListener.DataSource) is var source ? new HeldDatabase(source, source.ConnectionString) : null));
        }
        StartChecks.Add(services, new ListenerAtStart<TContext>());
        services.AddScoped<IAggregateHistory, PostgresAggregateHistory<TContext>>();
        services.AddScoped<IAuditAdmin, AuditAdmin<TContext>>();
        services.AddScoped<IBilledSends, PostgresBilledSends<TContext>>();
        services.AddScoped<IUsageRecords, PostgresUsageRecords<TContext>>();
        services.AddScoped<IPartitionClaims, PostgresPartitionClaims<TContext>>();
        services.AddScoped<IMemberships, PostgresMemberships<TContext>>();
        services.AddScoped<ITenantRoles, PostgresTenantRoles<TContext>>();
        services.AddScoped<IMemberPartitions, PostgresMemberPartitions<TContext>>();
        // Levee.Invitations' and Levee.Webhooks' where the app composes them, whichever is registered first; refused with the reference where it doesn't.
        services.TryAddScoped<IInvitations, UncomposedInvitations>();
        services.TryAddScoped<IWebhooks, UncomposedWebhooks>();
        // Levee.Identity's where the app composes it, whichever is registered first; refused with its reference where it doesn't.
        services.TryAddScoped<IStaff, UncomposedStaff>();
        // Levee.ApiAccess' where the app composes it, whichever is registered first; refused with its reference where it doesn't.
        services.TryAddScoped<IApiKeys, UncomposedApiKeys>();
        services.TryAddScoped<IRegisteredClients, UncomposedRegisteredClients>();
        services.TryAddScoped<ICredentialReceipts, UncomposedCredentialReceipts>();
        services.TryAddSingleton<IBilledSendLedger, PostgresBilledSendLedger>();
        services.TryAddSingleton<IUsageLedger, PostgresUsageLedger>();
        services.TryAddSingleton<IVendorKeyring, PostgresVendorKeyring>();
        // Over a test's in-memory ones, whichever is registered first: kept answers' tokens are the database's where there is one.
        services.Replace(ServiceDescriptor.Singleton<IKeptTokens, PostgresKeptTokens>());
        services.TryAddSingleton<IJobReach, PostgresJobReach>();
        services.TryAddSingleton<IOnceLedger, PostgresOnceLedger>();
        services.TryAddSingleton<IOAuthGrantLedger, PostgresOAuthGrantLedger>();
        services.TryAddSingleton<IOAuthGrantSeal>(provider => new DataProtectionOAuthGrantSeal(provider.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
        services.TryAddSingleton(provider => new OAuthGrants(provider.GetRequiredService<IOAuthGrantLedger>(), provider.GetRequiredService<IOAuthGrantSeal>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System) { Faults = provider.GetService<IGrantStoreFaults>() });
        services.AddScoped<IJobEnds, PostgresJobEnds<TContext>>();
        // Levee.Inbound's where the app composes it, whichever is registered first; refused with its reference where it doesn't.
        services.TryAddScoped<IInboundDeliveries, UncomposedInboundDeliveries>();
        services.AddScoped<ISealedRows, PostgresSealedRows<TContext>>();
        services.TryAddSingleton<ISealedKeyRing>(provider => new DataProtectionSealedKeyRing(provider.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
        // A [Cached] read's results, in this process and the app's IDistributedCache where it registers one.
        services.AddHybridCache();
        services.TryAddSingleton<IReadCache, HybridReadCache>();
        services.Replace(ServiceDescriptor.Singleton<IKeptStore, HybridKeptStore>());
        services.ConfigureDbContext<TContext>(o => o.AddInterceptors(OutsideOperationGuard.Instance, Aggregates.Instance)
            .ReplaceService<Microsoft.EntityFrameworkCore.Storage.IExceptionDetector, LeveeExceptionDetector>());
        // A module's repositories can't name the app's context, so they take DbContext: the operation's own instance.
        if (typeof(TContext) != typeof(DbContext))
        {
            services.AddScoped(typeof(DbContext), ContextAlias<TContext>.Resolve);
        }
        // The guard is on TContext alone: a second context would reach the database around every operation.
        services.AddSingleton<IValidateOptions<OneContext>>(provider =>
            new OneContextValidation(services, typeof(TContext), provider.GetRequiredService<IServiceScopeFactory>(), Validated.Log(provider)));
        services.AddOptions<OneContext>().ValidateOnStart();
        // Apart from OneContext, which the first operation also validates: a test's host may share one catalog across contexts,
        // and each versioned operation is checked again as it runs.
        services.AddSingleton<IValidateOptions<VersionedOperations>>(provider =>
            new VersionedOperationsValidation(typeof(TContext), provider.GetRequiredService<IServiceScopeFactory>(), Validated.Log(provider)));
        services.AddOptions<VersionedOperations>().ValidateOnStart();
        // Beside the unit of work's own checks: every port's setting and settings record, at a
        // Host's start, before anything listens.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PortSettings>, PortSettingsValidation>());
        services.AddOptions<PortSettings>().ValidateOnStart();
        // Verified TLS first, before anything connects; then the database as the app's role finds it.
        HeldConnection.Add(services, new HeldConnection(typeof(TContext), $"{typeof(TContext).Name}, the app's role", Held<TContext>));
        services.TryAddSingleton(provider => new TlsChecked(provider.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
            provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        StartChecks.Add(services, new TlsAtStart());
        services.TryAddSingleton<CeilingChecked>();
        StartChecks.Add(services, new CeilingAtStart());
        StartChecks.Add(services, new IsolationAtStart<TContext>());
        ModulesAtStart.Add(services);
        StartChecks.Add(services, new SealedAtStart<TContext>());
        StartChecks.Add(services, OAuthGrantStoreAtStart.Instance);
        StartChecks.Add(services, OAuthKeyRingAtStart.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, StartChecksHost>());
        // Here, since every Host (one that only works jobs too) has a unit of work, and this package has hosting, which the core doesn't.
        DevSinks.Register(services, Environment.GetEnvironmentVariable,
            provider => provider.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName);
        // Readiness, as the Host runs: each connection held above, and every one another package holds, probed as its role.
        HostStartedAt(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>, HeldConnectionChecks>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>, RecordedUsageChecks>());
        return services;
    }

    /// <summary>ASP.NET's health checks, and when the Host started, which a check's grace is counted from.</summary>
    internal static void HostStartedAt(IServiceCollection services)
    {
        services.AddHealthChecks();
        services.TryAddSingleton<HostStarted>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, HostStartedMark>());
    }

    internal static HeldDatabase Held<TContext>(IServiceProvider services) where TContext : DbContext =>
        DatabaseTls.Of(services.GetRequiredService<TContext>());
}

/// <summary>DbContext as the app's own context, registered by AddLeveePostgres alone: the one-context check knows it by this.</summary>
internal static class ContextAlias<TContext>
    where TContext : DbContext
{
    public static readonly Func<IServiceProvider, object> Resolve = provider => provider.GetRequiredService<TContext>();
}
