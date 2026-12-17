using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Levee.LeveeModule(typeof(Levee.ApiAccess.ApiAccessModule), ApiAccessSchema.Name, ApiAccessSchema.Version,
    Provides = [typeof(Levee.IApiKeys), typeof(Levee.IRegisteredClients)])]

namespace Levee.ApiAccess;

/// <summary>
/// API access: the API keys and OAuth clients a scope issues (<see cref="IApiKeys"/>, <see cref="IRegisteredClients"/>), and the
/// leads the app's credentials are written with (<see cref="CredentialLeads"/>), in the app's database. What only a Host serves,
/// the key scheme, is its Host side's (<c>Levee.ApiAccess.Host</c>); the access a credential limits its caller to stays the
/// pipeline's, in Levee's core.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ApiAccessModule : LeveeModule, ISchemaModule
{
    ModuleSchema ISchemaModule.Schema => ApiAccessSchema.Installed.Schema;

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        // Replacing core's refusals, whichever is registered first.
        services.Replace(ServiceDescriptor.Scoped<IApiKeys, PostgresApiKeys>());
        services.Replace(ServiceDescriptor.Scoped<IRegisteredClients, PostgresRegisteredClients>());
        services.Replace(ServiceDescriptor.Scoped<ICredentialReceipts, PostgresCredentialReceipts>());
        // TryAdd: a store registered before the composition (a test's own) is the one read.
        services.TryAddScoped<IApiKeyStore, PostgresApiKeyStore>();
        services.TryAddScoped<IRegisteredClientStore, PostgresRegisteredClientStore>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, ApiAccessAtStart>());
    }
}
