using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.EntityFrameworkCore;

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
        services.AddDbContext<TContext>((provider, options) =>
        {
            configure(provider, options);
            options.AddInterceptors(CeilingOpening.Instance);
        });
        services.AddSingleton(new SeparateContextRegistration(typeof(TContext)));
        HeldConnection.Add(services, new HeldConnection(typeof(TContext), typeof(TContext).Name, LeveePostgresServiceCollectionExtensions.Held<TContext>));
        return services;
    }
}

internal sealed record SeparateContextRegistration(Type Context);
