using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Host;

internal static class Identity
{
    // begin-snippet: separate-context-registration
    public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(configuration.GetConnectionString("Identity"))); // a role of its own
    // end-snippet
}
