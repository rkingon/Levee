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
            .AddKeyedSingleton("identity", (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
            .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")))
            .AddLeveeSeparateContext<UsersDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")));
    // end-snippet

    // An app whose people sign in with an external provider validates its tokens instead of AddLeveeIdentity.
    public static void AddExternalProvider(this WebApplicationBuilder builder)
    {
        // begin-snippet: host-sign-in
        // The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
        builder.Services.AddAuthentication().AddJwtBearer(options =>
        {
            options.Authority = builder.Configuration["Identity:Authority"];
            options.Audience = builder.Configuration["Identity:Audience"];
            options.MapInboundClaims = false;
        });
        // end-snippet
    }
}
