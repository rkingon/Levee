using Levee.Identity;
using Levee.Oxbow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A 0.13.1 installation whose people signed in by a scheme its app added to ASP.NET's registry as it ran: its store upgraded
/// as the Tool does, the two new tables the identity role's alone; the scheme added at start under its old name and issuer
/// signs them into their accounts while they link the tenant's provider supplied under a new name, which signs them in once
/// the old is retired. The old name is never the source's, so supplying it would sign no one in.
/// </summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_0_13_1_runtime_schemes_people_keep_their_accounts_through_it_added_at_start_their_tenants_supplied_one_linked_and_the_old_retired()
    {
        var (account, legacy, key) = ($"before-0-14-{Guid.NewGuid():N}", "acme-" + Guid.NewGuid().ToString("N")[..12], Guid.NewGuid().ToString("N"));
        var db = await DatabaseAsync(upgradedFrom: "0.13.1", identityFrom: "20261212000000_WebGuests", identityHeld: $"""
            insert into identity."AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed", "SecurityStamp", "ConcurrencyStamp",
              "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            values ('{account}', 'kim@acme.test', 'KIM@ACME.TEST', 'kim@acme.test', 'KIM@ACME.TEST', true, '{Guid.NewGuid():N}', '{Guid.NewGuid()}', false, false, true, 0);
            insert into identity."AspNetUserLogins" ("LoginProvider", "ProviderKey", "ProviderDisplayName", "UserId") values ('{legacy}', '{key}', 'Acme', '{account}');
            """);
        // The tenant's provider, as it usually is, under both names.
        var (tenants, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        // 0.13.1's installation has Oxbow's tables, which a Host holds only where it registers Oxbow.
        void Jobs(IServiceCollection s) =>
            s.AddLeveeOxbow(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "jobs", Password = "jobs" }.ConnectionString));
        Supply(name, tenants);

        // As each runtime role finds them: by oid, so a table it isn't granted reads as no privilege, never as no schema.
        async Task<string?> HeldAsync(string role)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = role, Password = role }.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                select string_agg(format('%s %s', c.relname, p), ', ' order by c.relname, p)
                from pg_class c join pg_namespace n on n.oid = c.relnamespace and n.nspname = 'identity',
                  unnest(array['DELETE', 'INSERT', 'SELECT', 'UPDATE']) p
                where c.relname in ('levee_external_schemes', 'levee_provisionings') and has_table_privilege(c.oid, p)
                """, connection);
            return await command.ExecuteScalarAsync(Ct) as string;
        }
        var (identity, app) = (await HeldAsync("identity"), await HeldAsync("app"));
        // Added at start as the example adds it: its tokens held to the issuer its logins were made at, byte for byte.
        void Legacy(IServiceCollection s)
        {
            Jobs(s);
            Reaching(keys, tenants)(s);
            s.AddAuthentication().AddOpenIdConnect(legacy, "Acme", o =>
            {
                o.Authority = tenants.Authority;
                o.TokenValidationParameters.IssuerValidator = (named, _, _) => string.Equals(named, tenants.Authority, StringComparison.Ordinal)
                    ? named
                    : throw new SecurityTokenInvalidIssuerException($"{named} isn't {tenants.Authority}.") { InvalidIssuer = named };
                o.ClientId = "levee-app";
                o.ClientSecret = "legacy-secret";
                o.ResponseType = OpenIdConnectResponseType.Code;
                o.ResponseMode = OpenIdConnectResponseMode.Query;
                o.CallbackPath = $"/signin-{legacy}";
                o.BackchannelHttpHandler = new ProviderNet(new EndpointGuard(new PublicResolver()), localhost: false, tenants);
            });
            s.PostConfigure<OpenIdConnectOptions>(legacy, o => o.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                o.MetadataAddress, new DiscoveryOf(tenants.Authority), new HttpDocumentRetriever(o.Backchannel) { RequireHttps = o.RequireHttpsMetadata }));
        }
        // Its provider's discovery naming another issuer, and a token endpoint of its own: nothing it names is reached, the
        // client secret sent nowhere.
        (tenants.MetadataIssuer, tenants.TokenAt) = ("https://elsewhere.test/", tenants.Authority + "elsewhere/token");
        var reachedBefore = ProviderNet.Reached.Count;
        Exception? misdiscovered;
        await using (var drifting = await HostAsync(db, Supplied, services: Legacy))
        {
            using var http = Client(drifting);
            misdiscovered = await Record.ExceptionAsync(async () => { using var _ = await ChallengeAsync(http, legacy); });
        }
        var reachedMisdiscovered = ProviderNet.Reached.Skip(reachedBefore).ToList();
        (tenants.MetadataIssuer, tenants.TokenAt) = (null, null);
        // Its discovery as it was, its tokens naming another issuer, for the same key: never the old account's.
        (tenants.MetadataIssuer, tenants.TokenIssuer) = (tenants.Authority, "https://elsewhere.test/");
        Exception? drifted;
        await using (var drifting = await HostAsync(db, Supplied, services: Legacy))
        {
            using var http = Client(drifting);
            using var challenged = await ChallengeAsync(http, legacy);
            drifted = await Record.ExceptionAsync(async () => { using var _ = await http.GetAsync(tenants.Approve(challenged, key), Ct); });
        }
        var redeemed = tenants.Secrets.ToList();
        (tenants.MetadataIssuer, tenants.TokenIssuer) = (null, null);
        string linked;
        await using (var upgraded = await HostAsync(db, Supplied, services: Legacy))
        {
            using var http = Client(upgraded);
            using var challenged = await ChallengeAsync(http, legacy);
            using var callback = await http.GetAsync(tenants.Approve(challenged, key), Ct);
            using var signedIn = await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
            Assert.Equal("/", signedIn.Headers.Location?.ToString());
            using var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", name));
            using var added = await CalledBackAsync(http, tenants.Approve(add, subject));
            linked = (await HolderOfAsync(upgraded, name, subject))!;
            using var fresh = Client(upgraded);
            using var challengedFresh = await ChallengeAsync(fresh, name);
            using var callbackFresh = await fresh.GetAsync(tenants.Approve(challengedFresh, subject), Ct);
            using var signedInFresh = await fresh.GetAsync(callbackFresh.Headers.Location!.ToString().TrimStart('/'), Ct);
            Assert.Equal("/", signedInFresh.Headers.Location?.ToString());
        }
        Supply(legacy, tenants);
        await using var retired = await HostAsync(db, Supplied, services: s =>
        {
            Jobs(s);
            Reaching(keys, tenants)(s);
        });
        using var again = Client(retired);
        using var supplyingTheOld = await ChallengeAsync(again, legacy);
        using var challengedAgain = await ChallengeAsync(again, name);
        using var callbackAgain = await again.GetAsync(tenants.Approve(challengedAgain, subject), Ct);
        using var signedInAgain = await again.GetAsync(callbackAgain.Headers.Location!.ToString().TrimStart('/'), Ct);
        var signedInAs = (await SendAsync(again, "identity.whoami", new { }, Access(await AuthorizedAsync(again)))).Body.GetProperty("subject").GetString();

        Assert.Contains("names the issuer https://elsewhere.test/", Assert.IsType<InvalidOperationException>(misdiscovered).ToString(), StringComparison.Ordinal);
        Assert.Equal([tenants.Authority + ".well-known/openid-configuration"], reachedMisdiscovered.Distinct());
        Assert.Equal(["legacy-secret"], redeemed);
        Assert.IsType<SecurityTokenInvalidIssuerException>(Assert.IsType<AuthenticationFailureException>(drifted).InnerException);
        Assert.All(["levee_external_schemes INSERT", "levee_external_schemes SELECT", "levee_provisionings INSERT", "levee_provisionings SELECT", "levee_provisionings UPDATE"],
            needed => Assert.Contains(needed, identity?.Split(", ") ?? []));
        Assert.Null(app);
        Assert.Equal(account, linked);
        Assert.Equal(tenants.Authority, await BoundAsync(db, name));
        Assert.StartsWith("/Identity/Account/Login", supplyingTheOld.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Null(await BoundAsync(db, legacy));
        Assert.Equal("/", signedInAgain.Headers.Location?.ToString());
        Assert.Equal(account, signedInAs);
        Assert.Equal(account, await HolderOfAsync(retired, name, subject));
        Assert.Equal(account, await HolderOfAsync(retired, legacy, key));
    }

    /// <summary>The example's discovery held to the issuer its logins were made at (Examples.Host's DiscoveryOf).</summary>
    private sealed class DiscoveryOf(string issuer) : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var document = await retriever.GetDocumentAsync(address, cancel);
            using var json = System.Text.Json.JsonDocument.Parse(document);
            var members = json.RootElement.EnumerateObject().Where(m => m.Name.Equals("issuer", StringComparison.OrdinalIgnoreCase)).ToList();
            var named = members is [{ Name: "issuer", Value.ValueKind: System.Text.Json.JsonValueKind.String } member] ? member.Value.GetString() : null;
            if (!string.Equals(named, issuer, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The discovery document at {address} names the issuer {named}, not {issuer}.");
            }
            return await OpenIdConnectConfigurationRetriever.GetAsync(address, new Read(address, document, retriever), cancel);
        }

        private sealed class Read(string address, string document, IDocumentRetriever retriever) : IDocumentRetriever
        {
            public Task<string> GetDocumentAsync(string at, CancellationToken cancel) =>
                at == address ? Task.FromResult(document) : retriever.GetDocumentAsync(at, cancel);
        }
    }
}
