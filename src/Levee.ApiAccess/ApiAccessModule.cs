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
        services.AddScoped<IOperationHandler<Levee.Admin.ListKeys, IReadOnlyList<Levee.Admin.KeyListed>>, ListKeysHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.IssueKey, Levee.Admin.CredentialAsked>, IssueKeyHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.RevokeKey, bool>, RevokeKeyHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ListClients, IReadOnlyList<Levee.Admin.ClientListed>>, ListClientsHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.IssueClient, Levee.Admin.CredentialAsked>, IssueClientHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.RevokeClient, bool>, RevokeClientHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ChangeClientAccess, bool>, ChangeClientAccessHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.PendingCredentials, IReadOnlyList<Levee.Admin.CredentialPending>>, PendingCredentialsHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.RedeemCredential, Levee.Admin.CredentialTaken>, RedeemCredentialHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.CancelCredential, bool>, CancelCredentialHandler>();
    }
}
