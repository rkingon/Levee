using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Examples.Application;
using Examples.Domain;
using Levee;
using Levee.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

internal static class ConnectionModel
{
    public const string ConnectionsTable = "tenant_connections";

    public const string TextLinesTable = "text_lines";

    public const string PlatformAccountsTable = "platform_accounts";

    public const string SentMessagesTable = "sent_messages";

    // begin-snippet: connection-mapping
    // A sealed credential is a column of its own, its ciphertext (AddLeveeConventions maps it); the row keyed by an id the app
    // picks, which the ciphertext is bound to.
    public static void MapConnections(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<TenantConnection>(e =>
        {
            e.ToTable(ConnectionsTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
        });
    // end-snippet

    public static void MapSentMessages(this ModelBuilder modelBuilder) => modelBuilder.Entity<SentMessage>(e => e.ToTable(SentMessagesTable));

    // Keyed as a tenant's connection is: by the id the app picks, which every sealed key on the row is bound to.
    public static void MapWebhookAccounts(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TextLine>(e =>
        {
            e.ToTable(TextLinesTable);
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<PlatformAccount>(e =>
        {
            e.ToTable(PlatformAccountsTable);
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).ValueGeneratedNever();
            e.HasIndex(a => a.Vendor).IsUnique();
        });
    }
}

internal sealed class EfTenantConnections(AppDbContext db) : ITenantConnections
{
    public void Add(TenantConnection connection) => db.Set<TenantConnection>().Add(connection);

    public Task<TenantConnection?> FindAsync(Guid id, CancellationToken ct) => db.Set<TenantConnection>().SingleOrDefaultAsync(c => c.Id == id, ct);
}

internal sealed class EfSentMessages(AppDbContext db) : ISentMessages
{
    public Task<SentMessage?> FindAsync(Guid connection, string acmeId, CancellationToken ct) =>
        db.Set<SentMessage>().SingleOrDefaultAsync(m => m.Connection == connection && m.AcmeId == acmeId, ct);
}

// begin-snippet: connection-send
// The tenant's account goes where Acme reads it, opened as it's sent: what goes in each header is a member of the account, by name,
// and the send is recorded as this connection.
internal sealed class AcmeAccountRates(AcmeLookupsApi lookups, AcmeTenantLedgerApi ledger) : IAccountRates
{
    public async Task<Result<decimal>> RateAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct) =>
        (await lookups.LookupAsync(area.Value, ProviderCredential.Headers(account, ("X-Acme-Account", a => a.Account), ("X-Acme-Key", a => a.Key)), ct))
            .Map(rate => rate.Cost);

    public async Task<Result<decimal>> BalanceAsync(string ledgerAccount, Sealed<AcmeLedgerClient> client, CancellationToken ct) =>
        (await ledger.BalanceAsync(ledgerAccount, ProviderCredential.ClientCredentials(client), ct)).Map(b => b.Available);
}
// end-snippet

// A page of one of Acme's feeds, read with the tenant's account as its prices are.
internal sealed class AcmeFeeds(AcmeLookupsApi lookups) : IAcmeFeeds
{
    public Task<Result<Examples.Contracts.AcmeFeedPage>> PageAsync(string feed, string? cursor, Sealed<AcmeAccount> account, CancellationToken ct) =>
        lookups.FeedAsync(feed, cursor, ProviderCredential.Headers(account, ("X-Acme-Account", a => a.Account), ("X-Acme-Key", a => a.Key)), ct);

    public Task<Result<Examples.Contracts.AcmeStatuses>> StatusesAsync(string acmeId, string? since, Sealed<AcmeAccount> account, CancellationToken ct) =>
        lookups.StatusesAsync(acmeId, since, ProviderCredential.Headers(account, ("X-Acme-Account", a => a.Account), ("X-Acme-Key", a => a.Key)), ct);
}

// begin-snippet: connection-basic
// A vendor that takes HTTP Basic: the username and password are two of the account's members, encoded as it's sent and
// never kept encoded.
internal static class AcmeArchiveCredential
{
    public static ProviderCredential Of(Sealed<AcmeAccount> account) => ProviderCredential.Basic(account, a => a.Account, a => a.Key);
}
// end-snippet

// begin-snippet: connection-client-credentials
// Acme's ledger, through each tenant's own client there: the token endpoint is the deployment's, which members are the
// client's is declared once, and Levee has each connection's token, keeps it for that connection, and has it again.
[Provider("acme_tenant_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmeTenantLedgerApi(ProviderClient<AcmeTenantLedgerApi> ledger)
{
    [ProviderAction("balances.find", Acts.Reads)]
    public Task<Result<AcmeBalance>> BalanceAsync(string account, ProviderCredential client, CancellationToken ct) =>
        ledger.SendAsync<AcmeBalance>(ProviderRequest.Get($"accounts/{Uri.EscapeDataString(account)}/balance").WithCredential(client), ct);
}

internal static class AcmeTenantLedgerSetup
{
    [AdapterSetup]
    internal static void AddAcmeTenantLedger(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeTenantLedgerApi, AcmeLedgerSettings>(settings => settings.Url)
            .AddLeveeConnectionClientCredentials<AcmeLedgerSettings, AcmeLedgerClient>(settings => settings.TokenUrl, c => c.ClientId, c => c.Secret,
                options => options.Scope = "balances.read");
}
// end-snippet

// begin-snippet: connection-stand-in
// Acme's API, sent each tenant's sealed account. On a developer's machine it may be a stand-in: https all the same, its
// certificate issued by a development CA this client alone trusts, named in appsettings.Development.json and nowhere else.
// Without it, the system's roots are trusted as ever.
internal static class AcmeLookupsSetup
{
    [AdapterSetup]
    internal static void AddAcmeLookups(IServiceCollection services, IConfiguration configuration)
    {
        var standIn = configuration["AcmeLookups:DevelopmentCa"];
        services.AddLeveeProvider<AcmeLookupsApi>(http => http.BaseAddress = new Uri(configuration["AcmeLookups:Url"] ?? "https://api.acme.example/"))
            .ConfigurePrimaryHttpMessageHandler((primary, _) =>
            {
                if (standIn is { Length: > 0 } && primary is SocketsHttpHandler sockets)
                {
                    // A development CA publishes no revocation list to check.
                    sockets.SslOptions.CertificateChainPolicy = new X509ChainPolicy
                    {
                        TrustMode = X509ChainTrustMode.CustomRootTrust,
                        CustomTrustStore = { X509CertificateLoader.LoadCertificateFromFile(standIn) },
                        RevocationMode = X509RevocationMode.NoCheck,
                    };
                }
            });
    }
}
// end-snippet
