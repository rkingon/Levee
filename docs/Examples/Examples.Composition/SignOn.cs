using Examples.Domain;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

public static class SignOnComposition
{
    // begin-snippet: scheme-secrets-registration
    // Where a confidential scheme's client secret is sealed: the provider's own row, its key the scheme's name. Levee opens it
    // as the code is redeemed and sends it to that issuer's token endpoint alone.
    public static IServiceCollection AddTenantsSignOnSecrets(this IServiceCollection services) =>
        services.AddLeveeSchemeSecrets<TenantSignOn, SignOnClient>(p => p.Client, c => c.Issuer, c => c.Secret);
    // end-snippet
}
