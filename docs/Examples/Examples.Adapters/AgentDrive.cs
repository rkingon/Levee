using System.Text.Json.Serialization;
using Examples.Application;
using Examples.Domain;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

internal static class AgentDriveModel
{
    public const string AgentDriveTable = "agent_drive_connections";

    // Held to its agent inside the tenant: the database shows the owner consenting for an agent that agent's rows alone.
    public static void MapAgentDrive(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<AgentDriveConnection>(e =>
        {
            e.ToTable(AgentDriveTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.HasScopeIsolation(c => c.Tenant);
            e.HasScopeHolderIsolation(c => c.Agent);
        });
}

internal sealed class EfAgentDriveConnections(AppDbContext db) : IAgentDriveConnections
{
    public void Add(AgentDriveConnection connection) => db.Set<AgentDriveConnection>().Add(connection);

    public Task<AgentDriveConnection?> FindAsync(Guid id, CancellationToken ct) => db.Set<AgentDriveConnection>().SingleOrDefaultAsync(c => c.Id == id, ct);

    public Task<AgentDriveConnection> GetAsync(Guid id, CancellationToken ct) => db.Set<AgentDriveConnection>().SingleAsync(c => c.Id == id, ct);
}

// begin-snippet: agent-consent-client
// An agent's Drive, its client at Acme the app's own for agents, with a callback of its own: who a consent reached is read
// once, with its token, before the app confirms it; everything else is sent under the consent that stands.
[Settings("AcmeAgentDrive")]
internal sealed partial record AcmeAgentDriveSettings(Uri Url, Uri AuthorizeUrl, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret, Uri RedirectUrl);

[Provider("acme_agent_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "An agent's Drive is reached under its owner's consent, and Acme's sandbox has no consent screen to grant one")]
internal sealed class AcmeAgentDriveApi(ProviderClient<AcmeAgentDriveApi> drive)
{
    [ProviderAction("me", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<AcmeDriveUser>> MeAsync(PendingConsent pending, CancellationToken ct) =>
        drive.SendAsync<AcmeDriveUser>(ProviderRequest.Get("me").WithCredential(ProviderCredential.Pending(pending)), ct);
}

internal sealed record AcmeDriveUser(string Id);

internal static class AcmeAgentDriveSetup
{
    [AdapterSetup]
    internal static void AddAcmeAgentDrive(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeAgentDriveApi, AcmeAgentDriveSettings>(settings => settings.Url)
            .AddLeveeAuthorizationCode<AcmeAgentDriveSettings>(
                settings => new AuthorizationCodeClient(settings.AuthorizeUrl, settings.TokenUrl, settings.ClientId, settings.ClientSecret, settings.RedirectUrl),
                options => options.Scope = "files.read profile offline_access");
}
// end-snippet

// begin-snippet: agent-consent-adapter
// The owner's consent for the agent: finished pending, read once, then confirmed in the app's write or rejected beside it.
internal sealed class AcmeAgentDrive(AcmeAgentDriveApi drive, AuthorizationCode<AcmeAgentDriveApi> consents) : IAgentDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<PendingConsent>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishPendingAsync(callback, ct);

    public async Task<Result<string>> AccountAsync(PendingConsent pending, CancellationToken ct) => (await drive.MeAsync(pending, ct)).Map(a => a.Id);

    public Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, CancellationToken ct) => consents.ConfirmAsync(pending, ct);

    public Task<Result<ConsentGeneration>> ConfirmContinuingAsync(PendingConsent pending, ConsentGeneration replaced, CancellationToken ct) =>
        consents.ConfirmContinuingAsync(pending, replaced, ct);

    public Task RejectAsync(PendingConsent pending, CancellationToken ct) => consents.RejectAsync(pending, ct);
}
// end-snippet
