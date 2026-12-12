using Levee;
using Levee.Client;

namespace Examples.Web;

/// <summary>The client's registration as a shared Web project holds it: the catalog is the web's that calls it.</summary>
public static class SharedPlatform
{
    // begin-snippet: web-shared-client
    public static IServiceCollection AddPlatform(this IServiceCollection services, OperationCatalog catalog, Uri platform)
    {
        services.AddLeveeClient(catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardAccessToken>();
        return services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
    }
    // end-snippet
}
