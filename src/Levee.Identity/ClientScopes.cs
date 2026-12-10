using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The operations' access words a server's client may narrow its token to with <c>scope=</c>, registered with OpenIddict so its
/// own scope check takes them: each that's an OAuth scope token, never one OpenID Connect reserves.
/// </summary>
internal sealed class ClientScopes(IServiceProvider services) : IPostConfigureOptions<OpenIddictServerOptions>
{
    public void PostConfigure(string? name, OpenIddictServerOptions server) => server.Scopes.UnionWith(Words(services));

    public static IEnumerable<string> Words(IServiceProvider services) =>
        services.GetRequiredService<OperationCatalog>().All.Select(o => o.Access).Where(ThirdParty.ScopeToken).Distinct(StringComparer.Ordinal);
}

/// <summary>
/// Discovery lists what it did before client credentials took scopes: OpenID Connect's and a third-party resource's words, never
/// every access word, which a connector reading <c>scopes_supported</c> could ask for and be refused.
/// </summary>
internal sealed class ClientScopesUnlisted(IServiceProvider services, LeveeIdentityOptions options)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleConfigurationRequestContext>()
        .UseSingletonHandler<ClientScopesUnlisted>()
        .SetOrder(OpenIddictServerHandlers.Discovery.AttachScopes.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleConfigurationRequestContext context)
    {
        var listed = options.ThirdParty is not null && options.Issuer is not null
            ? services.GetRequiredService<ThirdPartyResources>().Words.ToHashSet(StringComparer.Ordinal)
            : [];
        foreach (var word in ClientScopes.Words(services))
        {
            if (!listed.Contains(word) && word is not (Scopes.OpenId or Scopes.Profile or Scopes.OfflineAccess))
            {
                context.Scopes.Remove(word);
            }
        }
        return ValueTask.CompletedTask;
    }
}
