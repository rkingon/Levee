using System.Reflection;
using System.Data;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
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
        services.AddScoped<IUnitOfWorkFactory, PostgresUnitOfWorkFactory<TContext>>();
        services.TryAddSingleton<IsolationChecked>();
        services.AddScoped<IFlush, EfFlush<TContext>>();
        services.AddScoped<AmbientTransaction>();
        services.AddScoped<IAmbientTransaction>(provider => provider.GetRequiredService<AmbientTransaction>());
        services.AddSingleton<SignalHub<TContext>>();
        services.AddScoped<IChangeSignals, PostgresSignals<TContext>>();
        services.AddScoped<IAggregateHistory, PostgresAggregateHistory<TContext>>();
        services.AddScoped<IBilledSends, PostgresBilledSends<TContext>>();
        services.TryAddSingleton<IBilledSendLedger, PostgresBilledSendLedger>();
        // A [Cached] read's results, in this process and the app's IDistributedCache where it registers one.
        services.AddHybridCache();
        services.TryAddSingleton<IReadCache, HybridReadCache>();
        services.ConfigureDbContext<TContext>(o => o.AddInterceptors(OutsideOperationGuard.Instance, Aggregates.Instance)
            .ReplaceService<Microsoft.EntityFrameworkCore.Storage.IExceptionDetector, LeveeExceptionDetector>());
        // The guard is on TContext alone: a second context would reach the database around every operation.
        services.AddSingleton<IValidateOptions<OneContext>>(provider =>
            new OneContextValidation(services, typeof(TContext), provider.GetRequiredService<IServiceScopeFactory>(), Validated.Log(provider)));
        services.AddOptions<OneContext>().ValidateOnStart();
        // Apart from OneContext, which the first operation also validates: a test's host may share one catalog across contexts,
        // and each versioned operation is checked again as it runs.
        services.AddSingleton<IValidateOptions<VersionedOperations>>(provider =>
            new VersionedOperationsValidation(typeof(TContext), provider.GetRequiredService<IServiceScopeFactory>(), Validated.Log(provider)));
        services.AddOptions<VersionedOperations>().ValidateOnStart();
        // Beside the unit of work's own checks, since Levee's core holds no hosting: every port's setting and settings record, at a
        // Host's start, before anything listens.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PortSettings>, PortSettingsValidation>());
        services.AddOptions<PortSettings>().ValidateOnStart();
        // Verified TLS first, before anything connects; then the database as the app's role finds it.
        HeldConnection.Add(services, new HeldConnection(typeof(TContext), $"{typeof(TContext).Name}, the app's role", Held<TContext>));
        services.TryAddSingleton(provider => new TlsChecked(provider.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
            provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        StartChecks.Add(services, new TlsAtStart());
        StartChecks.Add(services, new IsolationAtStart<TContext>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, StartChecksHost>());
        return services;
    }

    internal static HeldDatabase Held<TContext>(IServiceProvider services) where TContext : DbContext =>
        DatabaseTls.Of(services.GetRequiredService<TContext>());
}

/// <summary>
/// A DbContext of a separate bounded context: a generic subdomain the app doesn't model (identity: OpenIddict's stores),
/// its tables apart from the app's, used by the library it serves and never by the app's own code (LEVEE018). Levee's
/// unit of work, guard and row-level security check are the app's context's alone; this one is outside every operation.
/// It names the library it serves, and maps that library's entities alone (or the app's subclasses of them): startup
/// refuses it if it maps anything else, or a table the app's context maps, since the app's own data is the app's context's.
/// </summary>
/// <param name="library">The library whose store it is, as its assemblies are named: <c>OpenIddict</c>.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("A library that keeps tables of its own (OpenIddict, an identity store)",
    Shape = "A context of its own marked [SeparateContext(\"Library\")], registered with AddLeveeSeparateContext<T>: outside every operation, mapping that library's entities alone, so two libraries (OpenIddict's applications and tokens, ASP.NET Core Identity's users) are two contexts. The app's own code never holds one: what it needs of the store is a port, and signing people in is an identity provider's (Signing people in, in production).",
    Index = "`[SeparateContext(\"Library\")]`, registered with `AddLeveeSeparateContext<T>`",
    Doc = "docs/postgres.md#Outside an operation")]
public sealed class SeparateContextAttribute(string library) : Attribute
{
    public string Library { get; } = library;
}

public static class LeveeSeparateContextServiceCollectionExtensions
{
    /// <summary>
    /// The one way a separate bounded context's store (<see cref="SeparateContextAttribute"/>) is registered: as itself, by
    /// <paramref name="configure"/>, connecting as a role of its own. Postgres keeps it apart from the app's data: the app's
    /// runtime role is granted only the tables Levee's policies hold, and this role none of them.
    /// </summary>
    public static IServiceCollection AddLeveeSeparateContext<TContext>(this IServiceCollection services, Action<DbContextOptionsBuilder> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(configure);
        return services.AddLeveeSeparateContext<TContext>((_, options) => configure(options));
    }

    /// <summary>
    /// As <see cref="AddLeveeSeparateContext{TContext}(IServiceCollection, Action{DbContextOptionsBuilder})"/>, configured with the
    /// container's services: its role's data source, registered once (<c>LeveeDataSource.Create</c>) rather than made per context.
    /// </summary>
    public static IServiceCollection AddLeveeSeparateContext<TContext>(this IServiceCollection services, Action<IServiceProvider, DbContextOptionsBuilder> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (!typeof(TContext).IsDefined(typeof(SeparateContextAttribute), inherit: false))
        {
            throw new InvalidOperationException($"{typeof(TContext).Name} isn't marked [SeparateContext(library)]: only a separate bounded context's store is registered this way.");
        }
        services.AddDbContext<TContext>(configure);
        services.AddSingleton(new SeparateContextRegistration(typeof(TContext)));
        HeldConnection.Add(services, new HeldConnection(typeof(TContext), typeof(TContext).Name, LeveePostgresServiceCollectionExtensions.Held<TContext>));
        return services;
    }
}

internal sealed record SeparateContextRegistration(Type Context);

/// <summary>
/// Work as the database's owner, outside any operation: a Tool's migrations and role bootstrap. Everything else reaches the
/// database only inside an operation's unit of work (LEVEE018 holds this to Tools and tests).
/// </summary>
public static class LeveeOwner
{
    // A count, not a flag: runs may nest and end in any order, and owner work lasts until the last has ended.
    private static readonly AsyncLocal<StrongBox<int>> Depth = new();

    internal static bool IsActive => Depth.Value is { Value: > 0 };

    /// <summary>
    /// Holds <paramref name="transaction"/>, the owner's own, across every scope until it ends, as a platform operation's is.
    /// Levee forces row-level security, so its policies bind the tables' owner too: a Tool's bootstrap write (the first
    /// operator, seeded before any exists to add one through the platform) is refused without it. A Tool's alone (LEVEE018).
    /// </summary>
    public static Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, CancellationToken ct) => AcrossScopesAsync(transaction, "public", ct);

    /// <summary>As <see cref="AcrossScopesAsync(System.Data.Common.DbTransaction, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, string schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(schema);
        if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException(PostgresChecks.NotAnIdentifier.Format(schema, nameof(schema)), nameof(schema));
        }
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: hold an open one across scopes, before its first write.");
        // The owner's is the most privileged connection there is; the Tool's environment was judged where its data source was made.
        if (!DatabaseTls.Relaxed.ContainsKey(DatabaseTls.Key(connection.ConnectionString)) && DatabaseTls.Weakness(connection.ConnectionString) is { } weak)
        {
            throw new InvalidOperationException(DataSourceChecks.OwnerUnverified.Format(weak));
        }
        await using var platform = connection.CreateCommand();
        platform.Transaction = transaction;
        // The owner's alone, by name: a runtime role's transaction across scopes would be a platform operation no access policy
        // decided, and a member of the owner's role may hold it without its rights (granted with neither inherit nor set).
        // Local to the transaction: its commit or rollback ends it, so nothing after runs across scopes unasked.
        platform.CommandText = $"""
            select set_config('levee.platform', 'on', true), current_user::text
            from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{schema}' and c.relname = 'levee_audit' and c.relowner = (select oid from pg_catalog.pg_roles where rolname = current_user)
            """;
        if (await platform.ExecuteScalarAsync(ct) is null)
        {
            throw new InvalidOperationException(PostgresChecks.AcrossScopesNotOwner.Format(schema));
        }
        // What the owner writes across scopes is no operation's, so no audit record moves a partition's generation: the one
        // every kept read is under moves instead, as this transaction commits.
        await using var moved = connection.CreateCommand();
        moved.Transaction = transaction;
        moved.CommandText = $"""
            do $levee$ begin
              if to_regprocedure('{schema}.levee_read_generation_count(text)') is not null then
                perform {schema}.levee_read_generation_count(null);
              end if;
            end $levee$
            """;
        await moved.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Lets the context run commands outside an operation until disposed.</summary>
    public static IDisposable Run()
    {
        var depth = Depth.Value ??= new StrongBox<int>();
        depth.Value++;
        return new Scope(depth);
    }

    private sealed class Scope(StrongBox<int> depth) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                depth.Value--;
            }
        }
    }
}

internal sealed class OneContext;

/// <summary>
/// Levee's start checks in <see cref="Microsoft.Extensions.Hosting.IHostedLifecycleService.StartingAsync"/>: after start's
/// options validation and before any hosted service starts, so a Host that would refuse its first operation neither serves
/// a request nor works a queue, and its start fails with the fix.
/// </summary>
internal sealed class StartChecksHost(IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => StartChecks.RunAsync(services, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The isolation check of the target the context's configured connection reaches, as the Host starts.</summary>
internal sealed class IsolationAtStart<TContext> : IStartCheck
    where TContext : DbContext
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
        ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<TContext>>(services).ProblemsAtStartAsync(ct);
}

internal sealed class PortSettings;

internal sealed class PortSettingsValidation(IServiceProvider services) : IValidateOptions<PortSettings>
{
    public ValidateOptionsResult Validate(string? name, PortSettings options) =>
        Configured.Problems(services, Assembly.GetEntryAssembly()) is { Count: > 0 } problems ? ValidateOptionsResult.Fail(problems) : ValidateOptionsResult.Success;
}

internal sealed class VersionedOperations;

/// <summary>
/// What start validates in a scope of its own: disposed asynchronously, as a scoped service that's only async-disposable
/// needs, and without its disposal deciding what was validated.
/// </summary>
internal static class Validated
{
    public static Microsoft.Extensions.Logging.ILogger Log(IServiceProvider provider) =>
        provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.EntityFrameworkCore")
        ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    // Options validation is synchronous: start waits on the disposal here, where nothing else runs.
    public static ValidateOptionsResult In(IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log, string of,
        Func<IServiceProvider, ValidateOptionsResult> validate)
    {
        var scope = OwnedScope.Of(scopes, log, of);
        try
        {
            return validate(scope.ServiceProvider);
        }
        finally
        {
            scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}

/// <summary>Every versioned operation in the catalog names one root of the app's context.</summary>
internal sealed class VersionedOperationsValidation(Type context, IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log)
    : IValidateOptions<VersionedOperations>
{
    public ValidateOptionsResult Validate(string? name, VersionedOperations options) => Validated.In(scopes, log, "the versioned operations' check", services =>
    {
        if (services.GetService<OperationCatalog>() is not { } catalog)
        {
            return ValidateOptionsResult.Success;
        }
        // A context unfit to run at all is refused for that, once.
        if ((OneContextValidation.Unconnected(services, context) ?? OneContextValidation.BuiltElsewhere(services, context)) is not null)
        {
            return ValidateOptionsResult.Success;
        }
        var db = (DbContext)services.GetRequiredService(context);
        if (OneContextValidation.Unfit(db) is not null)
        {
            return ValidateOptionsResult.Success;
        }
        var problems = catalog.All.Where(o => typeof(IVersionedOperation).IsAssignableFrom(o.InputType))
            .Select(o => VersionedRoots.Of(db, o.InputType).Problem).OfType<string>().ToList();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    });
}

internal sealed class OneContextValidation(IServiceCollection services, Type context, IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log)
    : IValidateOptions<OneContext>
{
    public ValidateOptionsResult Validate(string? name, OneContext options)
    {
        // By its options (AddDbContext, AddDbContextFactory), as itself or behind an interface (configured in OnConfiguring).
        var registered = services
            .SelectMany(d => Contexts(d).Select(t => (Context: t, Descriptor: d)))
            .Where(r => r.Context != context)
            .ToList();
        var sanctioned = services.Select(d => d.ImplementationInstance).OfType<SeparateContextRegistration>().Select(r => r.Context).ToHashSet();
        // A separate store registered any way but its own (keyed, behind an interface, through a factory) could connect as
        // anyone: it's one more context, refused as one.
        var others = registered
            .Where(r => !sanctioned.Contains(r.Context) || r.Descriptor.IsKeyedService || !Own(r.Descriptor, r.Context))
            .Select(r => r.Context)
            .Distinct()
            .ToList();
        if (others.Count > 0)
        {
            return ValidateOptionsResult.Fail(PostgresChecks.AnotherContext.Format(string.Join(", ", others.Select(t => t.Name)), context.Name));
        }
        // Resolved once at start, so a second registration of the same context would be an instance nothing here checked.
        if (sanctioned.Append(context).FirstOrDefault(t => services.Count(d => d.ServiceType == t) > 1) is { } twice)
        {
            return ValidateOptionsResult.Fail(PostgresChecks.RegisteredTwice.Format(twice.Name, twice == context ? "AddDbContext" : "AddLeveeSeparateContext"));
        }
        return Validated.In(scopes, log, "the context's check", resolved => Contexts(resolved, sanctioned));
    }

    /// <summary>The app's context and each separate one, as resolved: fit to run, each a library's alone, none connecting as the app.</summary>
    private ValidateOptionsResult Contexts(IServiceProvider resolved, HashSet<Type> sanctioned)
    {
        if ((Unconnected(resolved, context) ?? BuiltElsewhere(resolved, context)) is { } unfit)
        {
            return ValidateOptionsResult.Fail(unfit);
        }
        var app = (DbContext)resolved.GetRequiredService(context);
        if (Unfit(app) is { } problem)
        {
            return ValidateOptionsResult.Fail(problem);
        }
        var appRole = Role(app);
        foreach (var type in sanctioned)
        {
            var other = (DbContext)resolved.GetRequiredService(type);
            var library = type.GetCustomAttribute<SeparateContextAttribute>()!.Library;
            if (other.Model.GetEntityTypes().FirstOrDefault(e => !e.HasSharedClrType && !Of(e.ClrType, library)) is { } foreign)
            {
                return ValidateOptionsResult.Fail(foreign.ClrType.Assembly.IsDefined(typeof(LeveeRoleAttribute))
                    ? PostgresChecks.SeparateMapsAppEntity.Format(type.Name, library, foreign.ClrType.Name, context.Name)
                    : PostgresChecks.SeparateMapsForeign.Format(type.Name, library, foreign.ClrType.Name, context.Name));
            }
            if (Role(other) is { } role && string.Equals(role, appRole, StringComparison.Ordinal))
            {
                return ValidateOptionsResult.Fail(PostgresChecks.SeparateAsAppRole.Format(type.Name, role));
            }
        }
        return ValidateOptionsResult.Success;
    }

    /// <summary>
    /// Read from the options, before the context is made: EF refuses to make one whose own provider the app built while
    /// Levee's interceptors (one runs as each entity is read, a singleton) are added to it.
    /// </summary>
    /// <summary>Why <paramref name="context"/> can't be given a connection at all (its connection string unset, or naming no server), or null.</summary>
    public static string? Unconnected(IServiceProvider services, Type context)
    {
        try
        {
            var options = (DbContextOptions)services.GetRequiredService(typeof(DbContextOptions<>).MakeGenericType(context));
            return options.Extensions.OfType<RelationalOptionsExtension>().FirstOrDefault() is { Connection: null, ConnectionString: { } given }
                && string.IsNullOrWhiteSpace(given)
                ? PostgresChecks.NoConnection.Format(context.Name, "it's empty")
                : null;
        }
        // Npgsql refuses an empty connection string as the data source the context's options take is built.
        catch (ArgumentException refused)
        {
            return PostgresChecks.NoConnection.Format(context.Name, refused.Message);
        }
    }

    public static string? BuiltElsewhere(IServiceProvider services, Type context) =>
        ((DbContextOptions)services.GetRequiredService(typeof(DbContextOptions<>).MakeGenericType(context)))
            .FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.InternalServiceProvider is null
            ? null
            : PostgresChecks.InternalServiceProvider.Format(context.Name);

    /// <summary>The role a context connects as, from its connection's settings: nothing is sent to find out.</summary>
    private static string? Role(DbContext db) => (db.Database.GetDbConnection() as Npgsql.NpgsqlConnection)?.UserName;

    /// <summary>A registration AddDbContext makes for the context itself.</summary>
    private static bool Own(ServiceDescriptor d, Type context) =>
        d.ServiceType == context && (d.ImplementationType is null || d.ImplementationType == context)
        || d.ServiceType.IsGenericType && d.ServiceType.GenericTypeArguments is [var argument] && argument == context
            && d.ServiceType.GetGenericTypeDefinition() != typeof(IDbContextFactory<>);

    /// <summary>The contexts a registration provides: itself, its implementation, or the context its options or factory are for.</summary>
    private static IEnumerable<Type> Contexts(ServiceDescriptor d) =>
        new[] { d.ServiceType, d.IsKeyedService ? d.KeyedImplementationType : d.ImplementationType,
                (d.IsKeyedService ? d.KeyedImplementationInstance : d.ImplementationInstance)?.GetType() }
            .OfType<Type>()
            // EF's own generic registrations name the context they're for; a library's (a store generic over it) doesn't make one.
            .SelectMany(t => t.IsGenericType && t.Assembly == typeof(DbContext).Assembly ? t.GenericTypeArguments.Prepend(t) : [t])
            .Where(t => typeof(DbContext).IsAssignableFrom(t))
            .Distinct();

    /// <summary>
    /// The library's own type, or the app's subclass of one: its assembly named for the library. An assembly built with Levee
    /// (it carries a role) is the app's, never a library's, whatever the attribute names.
    /// </summary>
    private static bool Of(Type type, string library)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            var assembly = t.Assembly.GetName().Name ?? "";
            if ((assembly == library || assembly.StartsWith(library + ".", StringComparison.Ordinal)) && !t.Assembly.IsDefined(typeof(LeveeRoleAttribute)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>What the context's own configuration would undo: the guard, or a transaction the caller begins.</summary>
    public static string? Unfit(DbContext db)
    {
        var name = db.GetType().Name;
        var interceptors = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors;
        if (interceptors?.Contains(OutsideOperationGuard.Instance) != true || !interceptors.Contains(Aggregates.Instance))
        {
            return PostgresChecks.NoGuard.Format(name);
        }
        // Its commit is the connection's, not EF's (PostgresUnitOfWork.CommitAsync): an interceptor of EF's transactions would
        // see them open and never see them commit. EF's own aggregate is what runs, whether an interceptor came in the options
        // or was registered in EF's internal service provider.
        if (db.GetService<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptors>()
                .Aggregate<Microsoft.EntityFrameworkCore.Diagnostics.IDbTransactionInterceptor>() is { } effective)
        {
            var around = interceptors.Concat(db.GetService<IEnumerable<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>>())
                .OfType<Microsoft.EntityFrameworkCore.Diagnostics.IDbTransactionInterceptor>()
                .FirstOrDefault() ?? effective;
            return PostgresChecks.TransactionInterceptor.Format(name, around.GetType().Name);
        }
        // What an interceptor after Levee's changes as a save begins is written after the unit of work took what the save
        // writes, so no version is held to it; one before is seen like the handler's own change.
        if (interceptors.SkipWhile(i => i != Aggregates.Instance).Skip(1).OfType<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>().FirstOrDefault() is { } after)
        {
            return PostgresChecks.SaveInterceptorAfter.Format(name, after.GetType().Name);
        }
        if (AggregateLanguage.Problem(db.Model) is { } aggregates)
        {
            return $"{name}: {aggregates}";
        }
        return db.Database.CreateExecutionStrategy().RetriesOnFailure
            ? PostgresChecks.RetriesOnFailure.Format(name)
            : null;
    }
}

/// <summary>
/// The transactions Levee's units of work hold open: a command in any other (EF's own around SaveChanges) is outside every
/// operation. Each leaves as its unit of work ends, since Npgsql hands the same transaction object to the connection's next.
/// </summary>
internal static class LeveeTransactions
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Data.Common.DbTransaction, object> Began = [];

    public static void Add(System.Data.Common.DbTransaction transaction) => Began.AddOrUpdate(transaction, Began);

    public static void Remove(System.Data.Common.DbTransaction transaction) => Began.Remove(transaction);

    public static bool Contains(System.Data.Common.DbTransaction? transaction) => transaction is not null && Began.TryGetValue(transaction, out _);
}

/// <summary>
/// Refuses a command run outside a transaction the unit of work began: on the app's context, that's outside every operation (a
/// seeder, a context a Host resolved, SaveChanges in EF's own transaction), so not authorized, not scoped, not read-only when it
/// should be, not audited, and committed on its own.
/// </summary>
internal sealed class OutsideOperationGuard : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public static readonly OutsideOperationGuard Instance = new();

    private static void Check(System.Data.Common.DbCommand command)
    {
        if (!LeveeTransactions.Contains(command.Transaction) && !LeveeOwner.IsActive && !IsProbe(command))
        {
            throw new InvalidOperationException(PostgresChecks.OutsideAnOperation.Format(command.CommandText.Split('\n')[0]));
        }
    }

    /// <summary>EF's connection probe (CanConnect, a health check): it reads nothing and can change nothing.</summary>
    private static bool IsProbe(System.Data.Common.DbCommand command) =>
        command.Transaction is null && command.CommandText.Trim().Equals("SELECT 1", StringComparison.OrdinalIgnoreCase) && command.Parameters.Count == 0;

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> NonQueryExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> ScalarExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object>> ScalarExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }
}

internal sealed class EfFlush<TContext>(TContext db) : IFlush
    where TContext : DbContext
{
    public Task FlushAsync(CancellationToken ct) =>
        db.Database.CurrentTransaction is null
            ? throw new InvalidOperationException("A flush outside an operation's unit of work would commit on its own; flush only inside an operation.")
            : Aggregates.SaveAsync(db, ct);
}

internal sealed class AmbientTransaction : IAmbientTransaction
{
    public (System.Data.Common.DbConnection Connection, System.Data.Common.DbTransaction Transaction)? Current { get; set; }
}

/// <summary>
/// What `dotnet levee db schema --jobs` installs, Oxbow's defaults, by name: only to name the fix when the app doesn't register
/// Oxbow, never to leave them alone. A test holds it to Oxbow's own DDL.
/// </summary>
internal static class UnregisteredOxbow
{
    public static readonly string[] Tables =
    [
        "public.oxbow_job", "public.oxbow_leader", "public.oxbow_queue", "public.oxbow_migration", "public.oxbow_periodic_job",
        "public.oxbow_batch", "public.oxbow_rate_limit", "public.oxbow_job_step",
    ];
}

/// <summary>
/// Where a transaction resolves names: the isolation check holds for that target alone. The server is named by its address and
/// its start, since two clusters may share every name in it. Each part is its own, as quoted identifiers may hold any separator.
/// </summary>
internal sealed record IsolationTarget(string? Address, string? Port, string Started, string Database, string Role, string SearchPath);

/// <summary>
/// The targets a Host's isolation check passed, once per model and target: a table's policy comes with its migration, which runs
/// before the app does, and the same context type may reach another database or schema by its options. The Host's own, not
/// the process's: what it passed depends on what that Host registers (Oxbow's tables are left to the Host that registers it).
/// </summary>
internal sealed class IsolationChecked
{
    public System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), byte> Passed { get; } = new();
}

internal sealed class PostgresUnitOfWorkFactory<TContext>(TContext db, AmbientTransaction ambient, IOptions<OneContext> one,
    IEnumerable<OwnedRelations> owned, IsolationChecked isolated, IEnumerable<BilledActions> billed, TlsChecked tls, Microsoft.Extensions.Logging.ILoggerFactory? logs = null) : IUnitOfWorkFactory
    where TContext : DbContext
{
    // Outside a host nothing validates on start: the first operation does.
    private readonly OneContext _one = one.Value;

    /// <summary>
    /// Row-level security holds everything the context reads and writes: a migration that forgot a policy, or a view that reads
    /// around one, would otherwise open its rows to every tenant, since the runtime role is granted every table.
    /// </summary>
    private async Task VerifyIsolationAsync(CancellationToken ct)
    {
        // Every relation the model reads or writes, however it's mapped (split, as a view, through the search path), every one
        // in any schema the runtime role may read or write at all (raw SQL reaches by name what the model doesn't map), and
        // every relation a view among them reads, down to the tables. The tables a Levee package installs (Oxbow's queue,
        // named one by one) and EF's migration history are their owners', not the app's.
        // Each is judged by what it is, not by how EF maps it:
        // - a table: forced row-level security and a policy;
        // - a view: security_invoker, or an owner row-level security holds (neither a superuser nor bypassing it);
        // - a materialized view or a foreign table: refused, since row-level security can't hold either.
        // One that doesn't resolve can't be judged, so it fails too.
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var model = db.Model.GetRelationalModel();
        var names = model.Tables.Select(t => (t.Schema, t.Name)).Concat(model.Views.Select(v => (v.Schema, v.Name)))
            .Select(r => r.Schema is { } schema ? $"{Quote(schema)}.{Quote(r.Name)}" : Quote(r.Name))
            .Distinct()
            .ToArray();
        // Row-level security binds neither a superuser nor a role that bypasses it, and a table's owner can switch it off: the
        // app's role is none of these, or every policy below holds nothing.
        var unbound = await db.Database.SqlQuery<string>($"""
            select current_user || case when r.rolsuper then ' is a superuser' else ' bypasses row-level security' end as "Value"
            from pg_catalog.pg_roles r where r.rolname = current_user and (r.rolsuper or r.rolbypassrls)
            union all
            select current_user || ' owns ' || c.oid::regclass::text
            from pg_catalog.pg_class c join pg_catalog.pg_namespace s on s.oid = c.relnamespace
            where c.relrowsecurity and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
              and pg_catalog.pg_has_role(c.relowner, 'member')
            """).ToListAsync(ct);
        if (unbound.Count > 0)
        {
            throw new InvalidOperationException(PostgresChecks.RoleUnbound.Format(string.Join("; ", unbound.Order(StringComparer.Ordinal))));
        }
        var theirs = owned.SelectMany(o => o.Names).ToArray();
        // Registered, Oxbow's tables are left to it however it names them; one that's open then is no unregistered Oxbow's.
        var unregistered = theirs.Length == 0 ? UnregisteredOxbow.Tables : [];
        var open = await db.Database.SqlQuery<Unprotected>($"""
            with recursive mapped as (
              select n, to_regclass(n)::oid as oid from unnest({names}) n
              union
              select c.oid::regclass::text, c.oid
              from pg_catalog.pg_class c
              join pg_catalog.pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f')
                and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%' and has_schema_privilege(s.oid, 'usage')
                and not (s.nspname || '.' || c.relname = any ({theirs})) and c.relname <> '__EFMigrationsHistory'
                and not exists (select 1 from pg_catalog.pg_depend e where e.classid = 'pg_catalog.pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (has_table_privilege(c.oid, 'select') or has_table_privilege(c.oid, 'insert')
                  or has_table_privilege(c.oid, 'update') or has_table_privilege(c.oid, 'delete')
                  or has_any_column_privilege(c.oid, 'select') or has_any_column_privilege(c.oid, 'insert')
                  or has_any_column_privilege(c.oid, 'update'))
            ), reached(oid) as (
              select oid from mapped where oid is not null
              union
              select d.refobjid
              from reached
              join pg_catalog.pg_rewrite w on w.ev_class = reached.oid
              join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_rewrite'::regclass and d.objid = w.oid
                and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid <> reached.oid
            )
            select n || ': doesn''t exist yet' as "Value", false as "Oxbow" from mapped where oid is null
            union all
            select c.oid::regclass::text || case c.relkind
                when 'v' then ': a view that reads with its owner''s rights, and its owner is a superuser or bypasses row-level security'
                when 'm' then ': a materialized view, which row-level security can''t hold'
                when 'f' then ': a foreign table, which row-level security can''t hold'
                else ': no forced row-level security with a policy' end,
              s.nspname || '.' || c.relname = any ({unregistered})
            from reached
            join pg_catalog.pg_class c on c.oid = reached.oid
            join pg_catalog.pg_namespace s on s.oid = c.relnamespace
            left join pg_catalog.pg_roles r on r.oid = c.relowner
            where (c.relkind in ('r', 'p')
                and not (c.relrowsecurity and c.relforcerowsecurity and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = c.oid)))
              or (c.relkind = 'v'
                and not exists (select 1 from pg_catalog.pg_options_to_table(c.reloptions) o
                                where o.option_name = 'security_invoker' and o.option_value::boolean)
                and (r.rolsuper or r.rolbypassrls))
              or c.relkind in ('m', 'f')
            """).ToListAsync(ct);
        static string List(IEnumerable<Unprotected> relations) =>
            string.Join("; ", relations.Select(t => t.Value.Replace("\"", "", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var apps = open.Where(t => !t.Oxbow).ToArray();
        var oxbows = open.Where(t => t.Oxbow).ToArray();
        var refusals = new List<string>();
        if (apps.Length > 0)
        {
            refusals.Add(PostgresChecks.Unprotected.Format(List(apps)));
        }
        if (oxbows.Length > 0)
        {
            refusals.Add(PostgresChecks.OxbowUnregistered.Format(List(oxbows)));
        }
        if (apps.Length == 0)
        {
            refusals.AddRange(await ChildScopesAsync(ct));
        }
        // What a package holds the role to on its own tables, asked on the role's own connection, in this transaction.
        foreach (var verify in owned.Select(o => o.Verify).OfType<Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction?, CancellationToken, Task<IReadOnlyList<string>>>>())
        {
            refusals.AddRange(await verify(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(), ct));
        }
        if (await BilledSendChecks.MissingAsync(db, billed, ct) is { } unrecordable)
        {
            refusals.Add(unrecordable);
        }
        if (refusals.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", refusals));
        }
    }

    private sealed record Unprotected(string Value, bool Oxbow);

    /// <summary>How row-level security holds a table, policy by policy, with the columns each reads written as the policy writes them.</summary>
    private sealed record Policy(string Name, string Command, bool Permissive, string Roles, string[] Columns, string? Using, string? Check);

    /// <summary>A key from a child table to its root's, column to column, as the policies write their names.</summary>
    private sealed record Reference(string[] Child, string[] Root, bool Valid);

    /// <summary>
    /// Each child table held as its root is: its own policies the root's, over its own copy of the root's scope, and a key
    /// to the root over both, so no child of one scope sits under a root of another, and a root that loads loads every row
    /// it holds. The root's table is checked already; what this compares is the child's against it.
    /// </summary>
    private async Task<List<string>> ChildScopesAsync(CancellationToken ct)
    {
        var refusals = new List<string>();
        foreach (var root in db.Model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            foreach (var part in AggregateLanguage.Of(db.Model).PartsOf(root))
            {
                var (rootTable, childTable) = (AuditedAggregate.RelationOf(root), AuditedAggregate.RelationOf(part.Type));
                async Task<List<Policy>> PoliciesAsync(string relation) => await db.Database.SqlQuery<Policy>($"""
                    select p.polname::text as "Name", p.polcmd::text as "Command", p.polpermissive as "Permissive",
                      array_to_string(array(select r::regrole::text from unnest(p.polroles) r order by 1), ',') as "Roles",
                      array(select quote_ident(a.attname) from pg_catalog.pg_depend d
                            join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = d.refobjsubid
                            where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass
                              and d.refobjsubid > 0 order by 1) as "Columns",
                      pg_catalog.pg_get_expr(p.polqual, p.polrelid) as "Using", pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as "Check"
                    from pg_catalog.pg_policy p where p.polrelid = to_regclass({relation})
                    """).ToListAsync(ct);
                var (rootPolicies, childPolicies) = (await PoliciesAsync(rootTable), await PoliciesAsync(childTable));
                var references = await db.Database.SqlQuery<Reference>($"""
                    select array(select quote_ident(a.attname) from unnest(c.conkey) with ordinality k(n, i)
                                 join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n order by k.i) as "Child",
                      array(select quote_ident(a.attname) from unnest(c.confkey) with ordinality k(n, i)
                            join pg_catalog.pg_attribute a on a.attrelid = c.confrelid and a.attnum = k.n order by k.i) as "Root",
                      -- A key not validated proves nothing of the rows before it, and one over a null column holds no row at all.
                      c.convalidated and not exists (select 1 from unnest(c.conkey) k(n)
                        join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n where not a.attnotnull) as "Valid"
                    from pg_catalog.pg_constraint c
                    where c.contype = 'f' and c.conrelid = to_regclass({childTable}) and c.confrelid = to_regclass({rootTable})
                    """).ToListAsync(ct);
                var childTableName = TableOf(part.Type);
                var rootTableName = TableOf(root);
                var pairs = part.Parent.Properties.Zip(part.Parent.PrincipalKey.Properties,
                    (c, r) => (Child: Ident(c.GetColumnName(childTableName)!), Root: Ident(r.GetColumnName(rootTableName)!))).ToList();
                var scope = rootPolicies.SelectMany(p => p.Columns).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                var held = references.FirstOrDefault(r => r.Valid && pairs.All(p => Paired(r, p.Child, p.Root)) && scope.All(c => r.Root.Contains(c, StringComparer.Ordinal)));
                var example = scope.FirstOrDefault()?.Trim('"') ?? "tenant";
                object[] found = [childTableName.Name, root.ClrType.Name, part.Navigation.Name, rootTableName.Name, part.Type.ClrType.Name, example,
                    pairs[0].Child.Trim('"'), pairs[0].Root.Trim('"'), string.Join(", ", scope)];
                if (scope.Count > 0 && held is null)
                {
                    refusals.Add(PostgresChecks.ChildUnkeyed.Format(found));
                    continue;
                }
                // The child's policies, its scope columns written as the root's: the same, or a root could load what its child table hides.
                var mapped = childPolicies.Select(p => Mapped(p, held)).ToList();
                bool Same(Policy a, Policy b) => a.Name == b.Name && a.Command == b.Command && a.Permissive == b.Permissive && a.Roles == b.Roles
                    && a.Columns.SequenceEqual(b.Columns, StringComparer.Ordinal) && a.Using == b.Using && a.Check == b.Check;
                // Each column a child's policy reads is one of its key's to the root, so it's the root's scope by the key, never a
                // column of the child's own that only shares the root's name (a root whose scope is its id, a child on its own id).
                var keyed = held is null || childPolicies.All(p => p.Columns.All(c => held.Child.Contains(c, StringComparer.Ordinal)));
                if (!keyed || mapped.Count != rootPolicies.Count || !rootPolicies.All(r => mapped.Any(m => Same(r, m))))
                {
                    refusals.Add(scope.Count > 0 ? PostgresChecks.ChildPolicies.Format(found) : PostgresChecks.ChildNotShared.Format(found));
                }
            }
        }
        return refusals;
    }

    private static Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier TableOf(Microsoft.EntityFrameworkCore.Metadata.IEntityType type) =>
        Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());

    /// <summary>A column's name as Postgres's <c>quote_ident</c> writes it, and so as a policy's expression does.</summary>
    private static string Ident(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z_][a-z0-9_$]*$") ? name : $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static bool Paired(Reference reference, string child, string root) =>
        reference.Child.Select((c, i) => (c, r: reference.Root[i])).Any(p => p.c == child && p.r == root);

    /// <summary>A child's policy with each scope column it reads renamed to the root's it's keyed to.</summary>
    private static Policy Mapped(Policy policy, Reference? held)
    {
        if (held is null)
        {
            return policy;
        }
        string? Rename(string? expression)
        {
            if (expression is null)
            {
                return null;
            }
            foreach (var (c, r) in held.Child.Zip(held.Root).Where(p => policy.Columns.Contains(p.First, StringComparer.Ordinal)))
            {
                expression = System.Text.RegularExpressions.Regex.Replace(expression, $@"(?<![\w""]){System.Text.RegularExpressions.Regex.Escape(c)}(?![\w""])", r.Replace("$", "$$", StringComparison.Ordinal));
            }
            return expression;
        }
        var columns = policy.Columns.Select(c => held.Child.Zip(held.Root).FirstOrDefault(p => p.First == c).Second ?? c).Order(StringComparer.Ordinal).ToArray();
        return policy with { Columns = columns, Using = Rename(policy.Using), Check = Rename(policy.Check) };
    }

    private void Verify()
    {
        if (OneContextValidation.Unfit(db) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
    }

    public Error? Classify(Exception exception)
    {
        // The caller's cancellation is the dispatcher's to answer (Npgsql wraps the server's 57014 in it), never the store's.
        if (exception is OperationCanceledException)
        {
            return null;
        }
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case PostgresException pg:
                    return pg.SqlState switch
                    {
                        PostgresErrorCodes.ReadOnlySqlTransaction => Error.Forbidden(LeveeErrors.UndeclaredWrite, "It tried to write, but its contract declares only reads."),
                        PostgresErrorCodes.UniqueViolation => Error.Conflict(LeveeErrors.Conflict, $"That already exists ({pg.ConstraintName})."),
                        PostgresErrorCodes.InsufficientPrivilege when pg.MessageText.Contains("row-level security", StringComparison.Ordinal) =>
                            Error.Forbidden(LeveeErrors.ScopeViolation, "It tried to write outside its scope."),
                        // Any other integrity rule, or a trigger's refusal, at a statement or at COMMIT (deferred): not transient.
                        _ when pg.SqlState.StartsWith("23", StringComparison.Ordinal) || pg.SqlState == PostgresErrorCodes.RaiseException =>
                            Error.Conflict(LeveeErrors.ConstraintViolation, $"The database refused it ({pg.ConstraintName ?? pg.MessageText})."),
                        // A value its column's type refuses, such as a scope key that isn't the policy's uuid. The rest of class 22
                        // (division by zero, a bad regex) is the SQL's own bug.
                        "22P02" or "22003" or "22001" or "22007" or "22008" or "22021" or "22P05" =>
                            Error.Validation(LeveeErrors.InvalidValue, $"The database refused a value: {pg.MessageText}."),
                        PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected =>
                            Error.Unavailable(LeveeErrors.Contention, "It collided with another change; try again."),
                        _ when pg.IsTransient => Error.Unavailable(LeveeErrors.StoreUnavailable, "The database is busy; try again."),
                        // The server stopped it (an operator's cancel, a statement timeout, a shutdown, a session ended by an
                        // administrator), at a statement or at COMMIT: nothing of the request was wrong, so a repeat may help.
                        _ when pg.SqlState.StartsWith("57", StringComparison.Ordinal) =>
                            Error.Unavailable(LeveeErrors.StoreUnavailable, "The database stopped it; try again."),
                        _ => null,
                    };
                case DbUpdateConcurrencyException:
                    return Error.Conflict(LeveeErrors.Stale, "There was no row to change: another write changed it first, or it isn't this scope's.");
                // Npgsql's own timeouts come wrapped in it; a bare timeout is the handler's dependency's, not the store's.
                case NpgsqlException { IsTransient: true }:
                    return Error.Unavailable(LeveeErrors.StoreUnavailable, "The database couldn't be reached; try again.");
            }
        }
        return null;
    }

    /// <summary>
    /// Sets the transaction's scope, and who it runs as (the caller a job it enqueues may name: Levee.Oxbow's insert policy),
    /// and in the same round trip says where it resolves names.
    /// </summary>
    private Task<IsolationTarget> ScopeAsync(string key, string platform, Enqueuer caller, CancellationToken ct) => db.Database.SqlQuery<IsolationTarget>($"""
        select inet_server_addr()::text as "Address", inet_server_port()::text as "Port", extract(epoch from pg_postmaster_start_time())::text as "Started",
          current_database()::text as "Database", current_user::text as "Role", current_setting('search_path') as "SearchPath"
        from (select set_config('levee.scope', {key}, true), set_config('levee.platform', {platform}, true),
          set_config('levee.subject', {caller.Subject}, true), set_config('levee.system', {(caller.System ? "on" : "off")}, true),
          set_config('levee.caller_scope', {caller.Scope ?? ""}, true)) as scoped
        """).SingleAsync(ct);

    private async Task IsolatedAsync(IsolationTarget target, CancellationToken ct)
    {
        if (!isolated.Passed.ContainsKey((db.Model, target)))
        {
            await VerifyIsolationAsync(ct);
            isolated.Passed.TryAdd((db.Model, target), 0);
        }
    }

    /// <summary>
    /// The isolation check as the Host starts, against the target the context's own connection reaches, in a read-only
    /// transaction that's rolled back: a refusal is the Host's start's, not its first operation's, and so is a database start
    /// can't reach, since what its role reaches is then unknown.
    /// </summary>
    internal async Task<IReadOnlyList<string>> ProblemsAtStartAsync(CancellationToken ct)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            LeveeTransactions.Add(tx.GetDbTransaction());
            try
            {
                await db.Database.ExecuteSqlRawAsync("set transaction read only", ct);
                await IsolatedAsync(await ScopeAsync("", "off", new Enqueuer("", System: false, Scope: null), ct), ct);
                return [];
            }
            catch (InvalidOperationException refused) when (Npgsql(refused) is null)
            {
                return [refused.Message];
            }
            finally
            {
                LeveeTransactions.Remove(tx.GetDbTransaction());
            }
        }
        // EF wraps a connection that failed in its own exception.
        catch (Exception e) when (!ct.IsCancellationRequested && Npgsql(e) is { } unreachable)
        {
            return [DatabaseTlsChecks.Handshake(e) is { } untrusted
                ? DatabaseTlsChecks.Untrusted.Format(typeof(TContext).Name,
                    DatabaseTlsChecks.Against(new NpgsqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString).RootCertificate), untrusted.Message)
                : PostgresChecks.Unreachable.Format(typeof(TContext).Name, unreachable.Message)];
        }
        static NpgsqlException? Npgsql(Exception? e) => e switch { null => null, NpgsqlException n => n, _ => Npgsql(e.InnerException) };
    }

    public async Task<IUnitOfWork> BeginAsync(WorkScope scope, Principal principal, ITransactionWitness witness, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(witness);
        Verify();
        // A connection the Host's start didn't reach (one chosen per call) is held before it connects.
        tls.Verify(db);
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException($"{typeof(TContext).Name} already has a transaction: an operation's unit of work opens its own.");
        }
        var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        witness.TransactionOpened();
        LeveeTransactions.Add(tx.GetDbTransaction());
        try
        {
            if (scope.ReadOnly)
            {
                await db.Database.ExecuteSqlRawAsync("set transaction read only", ct);
            }
            // A target the Host's start didn't reach (a connection chosen per call, a server restarted since) is checked here.
            var target = await ScopeAsync(scope.Key ?? "", scope.Platform ? "on" : "off", Enqueuer.Of(principal), ct);
            await IsolatedAsync(target, ct);
            ambient.Current = (db.Database.GetDbConnection(), tx.GetDbTransaction());
            Aggregates.Begin(db);
            return new PostgresUnitOfWork(db, tx, scope, ambient, witness, target, logs);
        }
        catch
        {
            LeveeTransactions.Remove(tx.GetDbTransaction());
            await tx.DisposeAsync();
            throw;
        }
    }
}

// target: where the transaction resolves names (server, database, role, search path), as the factory read it.
internal sealed partial class PostgresUnitOfWork(DbContext db, IDbContextTransaction tx, WorkScope scope, AmbientTransaction ambient, ITransactionWitness witness,
    IsolationTarget target, Microsoft.Extensions.Logging.ILoggerFactory? logs) : IUnitOfWork
{
    private bool _committed;

    public WorkScope Scope => scope;

    public void Name(IVersionedOperation operation) => Aggregates.Name(db, operation);

    public void Expect() => Aggregates.Expect(db);

    private string Schema => db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";

    // Installations whose schema keeps a key with no lifetime, by model and target, once seen: checked before a step's claim, so
    // a handler never runs with a write whose key can't be kept.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), byte> Keeping = new();

    public async Task<IdempotencyClaim> ClaimAsync(IdempotencyKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Lifetime is null && !Keeping.ContainsKey((db.Model, target)))
        {
            var keeps = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select to_regprocedure('{Schema}.levee_idempotency_complete(text, text, text, text)') is not null as \"Value\"")).SingleAsync(ct);
            _ = keeps ? Keeping.TryAdd((db.Model, target), 0) : throw new InvalidOperationException(IdempotencyChecks.StepKeysNotInstalled.Format(Schema));
        }
        var answer = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_idempotency_claim({{0}}, {{1}}, {{2}}, {{3}}, {{4}})::text as \"Value\"",
            key.Subject, key.Operation, key.Key, key.InputHash, key.Replayable)).SingleAsync(ct);
        using var claim = System.Text.Json.JsonDocument.Parse(answer);
        return claim.RootElement.GetProperty("state").GetString() switch
        {
            "claimed" => new IdempotencyClaim.Claimed(),
            "mismatch" => new IdempotencyClaim.Mismatch(),
            "replayed" => new IdempotencyClaim.Replayed(),
            "kept" => new IdempotencyClaim.Kept(claim.RootElement.GetProperty("result").GetString()!),
            var state => throw new InvalidOperationException($"levee_idempotency_claim answered {state}, which isn't a claim's state."),
        };
    }

    private (IdempotencyKey Key, string? Result)? _kept;

    public void Keep(IdempotencyKey key, string? result) => _kept = (key, result);

    public async Task<Beside> BesideAsync(CancellationToken ct) => new(await BesideConnectionAsync(db, ct), Schema, target);

    // Installations whose runtime role reads generations, by where the transaction resolves names: once it does, it does.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Generations = new(StringComparer.Ordinal);

    // Each installation said once to keep nothing, so its log isn't a line per read.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Unkept = new(StringComparer.Ordinal);

    /// <summary>
    /// Null, so nothing is kept, where the installation keeps no generations (one from before 0.0.1-alpha.6.1, or a role not
    /// granted their reader): a read answered again from its handler is always right, so it's said and the read runs.
    /// </summary>
    public async Task<ReadGeneration?> ReadGenerationAsync(CancellationToken ct)
    {
        var installation = $"{target}|{Schema}";
        if (!Generations.ContainsKey(installation))
        {
            if (!await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_read_generations()'), 'execute'), false) as \"Value\"")).SingleAsync(ct))
            {
                if (Unkept.TryAdd(installation, true))
                {
                    LogUnkept(logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Schema);
                }
                return null;
            }
            Generations.TryAdd(installation, true);
        }
        var generation = await db.Database.SqlQuery<string?>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_read_generations() as \"Value\"")).SingleAsync(ct);
        return generation is null ? null : new ReadGeneration(target.ToString(), generation);
    }

    /// <summary>
    /// A connection of its own pool: the same server, database, role and search path as the context's, never enlisted in
    /// an ambient transaction. From the twin of a data source <see cref="LeveeDataSource"/> made, built the same way; otherwise a
    /// clone, which carries the credentials and the client certificate and SSL options callbacks, but not a root certificate callback.
    /// </summary>
    internal static async Task<NpgsqlConnection> BesideConnectionAsync(DbContext db, CancellationToken ct)
    {
        if (DatabaseTls.Of(db).Source is { } source && DatabaseTls.Made.TryGetValue(source, out var made))
        {
            return made.Beside.Value.CreateConnection();
        }
        var own = (NpgsqlConnection)db.Database.GetDbConnection();
        var settings = new NpgsqlConnectionStringBuilder(own.ConnectionString) { Enlist = false };
        settings.ApplicationName = Beside(settings.ApplicationName);
        // Asynchronously, as the app's password provider may be async alone.
        return await own.CloneWithAsync(settings.ConnectionString, ct);
    }

    internal static string Beside(string? applicationName) => $"{applicationName}{(string.IsNullOrEmpty(applicationName) ? "" : " ")}levee:beside";

    public async Task SweepProcessKeysAsync(string jobs, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_idempotency_sweep_processes({{0}}::regclass)", jobs), ct);

    private AuditEntry? _audit;

    public void Audit(AuditEntry entry) => _audit = entry ?? throw new ArgumentNullException(nameof(entry));

    // Where the writer of this release is installed, by connection and schema: once it is, it stays.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Upgraded = new(StringComparer.Ordinal);

    /// <summary>
    /// Through <c>levee_audit_write</c>, the one way the runtime role may add to the audit, in this transaction, at its time.
    /// Each aggregate's table, and each child row's, is resolved here, in the operation's own session, as EF's statements were.
    /// An installation not yet upgraded is written through the writer it has, so it keeps auditing while the owner upgrades it.
    /// </summary>
    private async Task WriteAuditAsync(AuditEntry entry, CancellationToken ct)
    {
        var schema = Schema;
        var id = Guid.CreateVersion7(entry.At);
        var written = Aggregates.Written(db);
        var installation = $"{db.Database.GetConnectionString()}|{schema}";
        if (!Upgraded.ContainsKey(installation))
        {
            if (await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null as \"Value\"")).SingleAsync(ct))
            {
                Upgraded.TryAdd(installation, true);
            }
            else
            {
                await WriteBeforeAsync(schema, id, entry, ct);
                return;
            }
        }
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($$"""
            select {{schema}}.levee_audit_write({0}, {1}, {2}, {3}, {4}::jsonb, coalesce((
              select jsonb_agg(jsonb_build_object('root_schema', s.nspname, 'root_table', c.relname, 'root_id', w.id,
                'version_from', w.version_from, 'version_to', w.version_to, 'parts', (
                select coalesce(jsonb_agg(jsonb_build_object('seq', p.seq, 'part_schema', ps.nspname, 'part_table', pc.relname, 'part_id', p.id,
                  'change', p.change, 'changes', p.changes) order by p.seq), '[]'::jsonb)
                from jsonb_to_recordset(w.parts) as p(seq integer, relation text, id text, change text, changes jsonb)
                join pg_catalog.pg_class pc on pc.oid = to_regclass(p.relation)
                join pg_catalog.pg_namespace ps on ps.oid = pc.relnamespace)))
              from jsonb_to_recordset({5}::jsonb) as w(relation text, id text, version_from bigint, version_to bigint, parts jsonb)
              join pg_catalog.pg_class c on c.oid = to_regclass(w.relation)
              join pg_catalog.pg_namespace s on s.oid = c.relnamespace), '[]'::jsonb), {6}::jsonb)
            """, id, entry.Scope, entry.Subject, entry.Operation, entry.Input,
            AuditedAggregate.Json(written, Aggregates.Versions(db), Aggregates.PartsWritten(db)), entry.Facts()), ct);
    }

    /// <summary>
    /// The writer an installation from before 0.0.1-alpha.5 has: the record alone. What it saved is named once the owner
    /// upgrades it, from then on.
    /// </summary>
    private Task<int> WriteBeforeAsync(string schema, Guid id, AuditEntry entry, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {schema}.levee_audit_write({{0}}, {{1}}, {{2}}, {{3}}, {{4}}::jsonb)",
            id, entry.Scope, entry.Subject, entry.Operation, entry.Input), ct);

    public async Task CommitAsync(CancellationToken ct)
    {
        await Aggregates.SaveAsync(db, ct);
        // After the last save, so it names every aggregate the operation wrote.
        if (_audit is { } audit)
        {
            await WriteAuditAsync(audit, ct);
        }
        // Last before COMMIT, so a key's lifetime starts as its write lands, not as its handler returned.
        if (_kept is var (key, result))
        {
            var kept = new NpgsqlParameter<string?>("result", NpgsqlTypes.NpgsqlDbType.Text) { TypedValue = result };
            await db.Database.ExecuteSqlAsync(key.Lifetime is { } lifetime
                ? System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    $"select {Schema}.levee_idempotency_complete({{0}}, {{1}}, {{2}}, {{3}}, {{4}})", key.Subject, key.Operation, key.Key, kept, lifetime)
                : System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    $"select {Schema}.levee_idempotency_complete({{0}}, {{1}}, {{2}}, {{3}})", key.Subject, key.Operation, key.Key, kept), ct);
        }
        // The last point the caller's cancellation is heard: COMMIT, once sent, is waited for.
        ct.ThrowIfCancellationRequested();
        var answer = await CommitOnServerAsync();
        _committed = answer.Outcome == TransactionOutcome.Committed;
        witness.TransactionEnded(answer.Outcome);
        if (answer.Failure is { } failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>
    /// What the server answered to COMMIT, the one source of how the transaction ended. Postgres answers COMMIT in an aborted
    /// transaction with ROLLBACK, and no error, so the statement before it in the same round trip asks first: in an aborted
    /// transaction it's refused (25P02) and COMMIT never runs. It's the connection's own batch, not EF's transaction, since EF
    /// runs its interceptors and diagnostics after the server answered, inside the same call.
    /// </summary>
    private async Task<(TransactionOutcome Outcome, Exception? Failure)> CommitOnServerAsync()
    {
        var transaction = (NpgsqlTransaction)tx.GetDbTransaction();
        await using var commit = new NpgsqlBatch(transaction.Connection, transaction)
        {
            BatchCommands = { new NpgsqlBatchCommand("SELECT 1"), new NpgsqlBatchCommand("COMMIT") },
        };
        try
        {
            await commit.ExecuteNonQueryAsync(CancellationToken.None);
            return (TransactionOutcome.Committed, null);
        }
        catch (PostgresException aborted) when (aborted.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return (TransactionOutcome.RolledBack, new TransactionAbortedException(aborted));
        }
        // An ERROR answered to COMMIT (a deferred constraint, a serialization failure) is its rollback, confirmed.
        catch (PostgresException refused) when (refused.InvariantSeverity == "ERROR")
        {
            return (TransactionOutcome.RolledBack, refused);
        }
        // No answer, or one that ends the session, confirms nothing: a backend terminated as it waits on a synchronous replica
        // has already committed locally, and says so only in a FATAL.
        catch (NpgsqlException lost)
        {
            return (TransactionOutcome.Unknown, new CommitUnconfirmedException(lost));
        }
        catch (Exception other)
        {
            return (TransactionOutcome.Unknown, other);
        }
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "[Cached] reads aren't kept: {Schema}'s Levee schema keeps no read generations the runtime role reads. Run LeveeSchema.Upgrade as the owner, then Levee's grants")]
    private static partial void LogUnkept(Microsoft.Extensions.Logging.ILogger logger, string schema);

    public async ValueTask DisposeAsync()
    {
        ambient.Current = null;
        Aggregates.End(db);
        LeveeTransactions.Remove(tx.GetDbTransaction());
        if (!_committed)
        {
            try
            {
                await tx.RollbackAsync();
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                // The connection broke or the transaction already ended: there's nothing left to roll back.
            }
        }
        await tx.DisposeAsync();
    }
}
