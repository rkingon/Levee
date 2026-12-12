using System.Reflection;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.EntityFrameworkCore;

internal sealed class OneContext;

internal sealed class OneContextValidation(IServiceCollection services, Type context, IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log)
    : IValidateOptions<OneContext>
{
    public ValidateOptionsResult Validate(string? name, OneContext options)
    {
        var alias = typeof(ContextAlias<>).MakeGenericType(context).GetField(nameof(ContextAlias<DbContext>.Resolve))!.GetValue(null);
        // By its options (AddDbContext, AddDbContextFactory), as itself or behind an interface (configured in OnConfiguring).
        var registered = services
            .Where(d => !Aliased(d, alias))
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
        // The operation's unit of work, its flush and a module's repository (DbContext) each resolve it: one instance only if scoped.
        if (services.FirstOrDefault(d => d.ServiceType == context && !d.IsKeyedService) is { Lifetime: not ServiceLifetime.Scoped } unscoped)
        {
            return ValidateOptionsResult.Fail(PostgresChecks.ContextNotScoped.Format(context.Name, unscoped.Lifetime.ToString().ToLowerInvariant()));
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

    /// <summary>AddLeveePostgres' own DbContext for the context, unkeyed and scoped: the context itself, as a module's repository takes it.</summary>
    private static bool Aliased(ServiceDescriptor d, object? alias) =>
        d is { IsKeyedService: false, Lifetime: ServiceLifetime.Scoped } && d.ServiceType == typeof(DbContext) && ReferenceEquals(d.ImplementationFactory, alias);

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
        if ((AggregateLanguage.Problem(db.Model) ?? Inputs.Of(db.Model).Problem) is { } aggregates)
        {
            return $"{name}: {aggregates}";
        }
        return db.Database.CreateExecutionStrategy().RetriesOnFailure
            ? PostgresChecks.RetriesOnFailure.Format(name)
            : null;
    }
}
