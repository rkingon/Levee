using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Examples.Host;

internal static class Identity
{
    // begin-snippet: separate-context-registration
    public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
        services
            .AddKeyedSingleton(nameof(IdentityDb), (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
            .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>(nameof(IdentityDb))));
    // end-snippet
}
