// fires: LEVEE040
// role: Host
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Wrong.Levee040;

internal static class Database
{
    // begin-snippet: levee040-wrong
    public static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(_ => NpgsqlDataSource.Create(configuration.GetConnectionString("Postgres")!));
    // end-snippet
}
