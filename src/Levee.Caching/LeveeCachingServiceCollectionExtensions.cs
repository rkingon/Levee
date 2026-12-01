using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Caching;

public static class LeveeCachingServiceCollectionExtensions
{
    /// <summary>
    /// <see cref="ICache"/> over .NET's <c>HybridCache</c>, as its store: entries in this process's memory, and in the distributed
    /// store when one is registered (<c>AddStackExchangeRedisCache</c> for Valkey or Redis, the app's choice), each written as the
    /// contract wire writes it. <paramref name="configure"/> sets HybridCache's own options: its default expiry, its sizes.
    /// Invalidation reaches the distributed store and this process; another process answers what it last read until its local
    /// expiry.
    /// </summary>
    public static IServiceCollection AddLeveeCaching(this IServiceCollection services, Action<HybridCacheOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(ICache) && d.ImplementationType == typeof(LeveeCache)))
        {
            return services;
        }
        _ = configure is null ? services.AddHybridCache() : services.AddHybridCache(configure);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICache, LeveeCache>();
        return services;
    }
}
