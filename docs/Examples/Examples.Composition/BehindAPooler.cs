using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Examples.Composition;

internal static class BehindAPooler
{
    // begin-snippet: behind-a-pooler
    public static IServiceCollection AddPostgresBehindAPooler(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // The operations through the pooler: Postgres:Logins:app:Host, :Port and :PoolMode=Transaction.
        services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
        services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        // The signals listened for at Postgres itself: Postgres:Logins:listen, the app's role on the server's own Host and Port.
        services.AddLeveePostgres<AppDbContext>(listen: _ => LeveeDataSource.Create(configuration, environment, "listen"));
        return services;
    }
    // end-snippet
}
