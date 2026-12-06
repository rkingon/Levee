using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Examples.Composition;

internal static class IdentityStore
{
    // begin-snippet: separate-context-registration
    public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
        services
            .AddKeyedSingleton("identity", (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
            .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")))
            .AddLeveeSeparateContext<UsersDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")));
    // end-snippet
}
