using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

public static class LeveeServiceCollectionExtensions
{
    /// <summary>
    /// The pipeline over <paramref name="catalog"/>. Called by the generated <c>AddLeveeOperations</c>, which also registers
    /// every handler; the app adds its <see cref="IAccessPolicy"/> and a unit of work (<c>AddLeveePostgres</c>).
    /// </summary>
    public static IServiceCollection AddLevee(this IServiceCollection services, OperationCatalog catalog, Action<LeveeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        RequestSpans.Listen();
        var options = new LeveeOptions();
        configure?.Invoke(options);
        services.AddSingleton(new OperationCatalogPart(catalog.All, catalog.Refusals));
        // The generated catalog, whatever was registered before: a catalog built by hand claims flags no rule checked.
        services.RemoveAll<OperationCatalog>();
        services.AddSingleton(provider =>
        {
            var parts = provider.GetServices<OperationCatalogPart>().ToList();
            return new OperationCatalog(parts.SelectMany(p => p.Operations), parts.SelectMany(p => p.Refusals));
        });
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        // Every port's setting before the first operation, however the process began: a host's start checks them too where the
        // unit of work registers that check, and a Tool checks each only as it resolves.
        services.AddSingleton(provider => PortChoice.Problems(provider.GetServices<PortChoice>(), System.Reflection.Assembly.GetEntryAssembly()) is { Count: > 0 } problems
            ? throw new InvalidOperationException(string.Join(" ", problems))
            : ActivatorUtilities.CreateInstance<Dispatcher>(provider) is var dispatcher && provider.GetService<ObservedEvents>() is { Drains.Count: > 0 } events
                ? Observing(dispatcher, events)
                : dispatcher);
        services.AddScoped<CurrentOperation>();
        services.AddScoped<CurrentSubscription>();
        return services;
    }

    private static Dispatcher Observing(Dispatcher dispatcher, ObservedEvents events)
    {
        dispatcher.Events = events;
        return dispatcher;
    }

    /// <summary>
    /// More operations in the catalog: a test's own, on top of the app's composition. The catalog is the sum of every part;
    /// a name in two parts fails when it's first resolved.
    /// </summary>
    public static IServiceCollection AddLeveePart(this IServiceCollection services, IEnumerable<OperationDescriptor> operations)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(operations);
        return services.AddSingleton(new OperationCatalogPart([.. operations]));
    }
}
