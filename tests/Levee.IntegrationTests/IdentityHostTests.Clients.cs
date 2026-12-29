using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.ApiAccess;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;

namespace Levee.IntegrationTests;

/// <summary>
/// 0.12.0's registered clients, over HTTP, against Postgres as the least-privilege roles: a client an app already had, adopted by
/// the owner under its own id; one let in only by its hand-over write; a token narrowed by its request's scope=; and an
/// organization's client, held to the projects under it.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<(HttpStatusCode Status, JsonElement Body)> ScopedTokenAsync(HttpClient http, string client, string secret, string scope)
    {
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client, ["client_secret"] = secret, ["scope"] = scope,
        }), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    private static async Task<bool> AdoptAsync(Database db, string scope, Guid id, string clientId, string secret, string[] access,
        System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted, string schema = "public")
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(isolation, Ct);
        var made = await LeveeOwner.AdoptClientAsync(transaction, scope, id, clientId, SHA256.HashData(Encoding.UTF8.GetBytes(secret)), access, schema, Ct);
        await transaction.CommitAsync(Ct);
        return made;
    }

    // Levee's clients unit's own settings, as the owner sets them, to read what a Host's functions answer.
    private static async Task<object?> AsClientsUnitAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using (var unit = new NpgsqlCommand(
            "select set_config('levee.platform', 'on', false), set_config('levee.system', 'on', false), set_config('levee.subject', 'levee.clients', false)", connection))
        {
            await unit.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<string?> PermissionsAsync(Database db, string client) =>
        await OwnerScalarAsync(db, $"select \"Permissions\" from identity.\"OpenIddictApplications\" where \"ClientId\" = '{client}'") as string;

    [Fact]
    public async Task An_adopted_client_keeps_its_own_id_and_secret_and_the_id_is_its_rows_for_good()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var id = Guid.CreateVersion7();
        const string secret = "an-existing-secret-of-the-other-providers-0123456789";

        Assert.True(await AdoptAsync(db, "acme:live", id, "billing-sync", secret, ["integration", "signed-in"]));
        Assert.False(await AdoptAsync(db, "acme:live", id, "billing-sync", secret, ["signed-in", "integration"]));
        Assert.Equal(ProbeClientState.Pending, (await ListedAsync(app, ada, "acme:live", "billing-sync")).State);

        // Its token names it under lvs/, so the app's own id is never a person's or the system's subject.
        var token = (await ClientTokenAsync(http, "billing-sync", secret)).Body.GetProperty("access_token").GetString();
        var who = await SendAsync(http, "identity.whoami", new { }, token);
        Assert.Equal("Integration:lvs/billing-sync:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal(ProbeClientState.Active, (await ListedAsync(app, ada, "acme:live", "billing-sync")).State);
        // A rerun after its first token finds its own copy at the provider, and keeps it as it is.
        Assert.False(await AdoptAsync(db, "acme:live", id, "billing-sync", secret, ["integration", "signed-in"]));

        // Never an id under a lead of the app's credentials, of any kind, nor one with what an OAuth client id isn't.
        foreach (var bad in new[] { "sample_abc", "samplek_x", "samplec_x", "lvs/billing", "has space", "https://example.test/c", "" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), bad, secret, ["integration"]));
        }
        // The id, or the row, held by another: refused, never kept silently.
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:test", Guid.CreateVersion7(), "billing-sync", secret, ["integration"]));
        Assert.Contains("billing-sync", elsewhere.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:live", id, "billing-other", secret, ["integration"]));
        // An id the Tool's client has, and the Tool's client at an adopted id, are each refused where they're made.
        foreach (var tools in new[] { "acme-live", "web" })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), tools, secret, ["integration"]));
        }
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_registered_client where client_id in ('acme-live', 'web')"));
        // The Tool's save holds one connection, its reservation's, through its commit.
        await using (var single = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { MaxPoolSize = 1, Timeout = 5 }.ConnectionString))
        {
            await LeveeIdentitySetup.ScopedClientAsync(single, "acme-live", "acme-live-secret", "acme:live", ["signed-in", "integration"], Ct);
        }
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.ScopedClientAsync(source, "billing-sync", "x", "acme:live", ["integration"], Ct));
            Assert.Equal(IdentitySetupChecks.ClientRegistered.Format("billing-sync"), refused.Message);
            var led = await Assert.ThrowsAsync<ArgumentException>(() => LeveeIdentitySetup.PlatformClientAsync(source, "lvs/billing-sync", "x", ["signed-in"], Ct));
            Assert.StartsWith(IdentitySetupChecks.ClientLed.Format("lvs/billing-sync", "lvs/"), led.Message, StringComparison.Ordinal);
        }
        // A snapshot taken before the reservation's lock could miss what committed while it waited.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "billing-later", secret, ["integration"], System.Data.IsolationLevel.RepeatableRead));

        // A Host from before reads none of it: its subject there would be its bare id.
        Assert.Equal(0L, await AsClientsUnitAsync(db, "select count(*) from levee_registered_client_resolve('billing-sync')"));
        Assert.Equal(1L, await AsClientsUnitAsync(db, "select count(*) from levee_registered_client_find('billing-sync')"));

        // Revoked, it's refused, its tokens stop, and its id is still no one else's.
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeClient(id, "acme:live"), ada, Ct)).Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, "billing-sync", secret)));
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.ScopedClientAsync(source, "billing-sync", "x", "acme:live", ["integration"], Ct));
        }
    }

    [Fact]
    public async Task An_id_adopted_in_one_schema_is_refused_in_another_before_either_has_a_token()
    {
        var db = await DatabaseAsync();
        // Another app's schema in the database, API access its own too; one with none adopts nothing.
        await OwnerScalarAsync(db, "create schema billing; " + LeveeSchema.Create("billing"));
        const string secret = "an-existing-secret-of-the-other-providers-0123456789";
        var uninstalled = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-early", secret, ["integration"], schema: "billing"));
        Assert.Equal(PostgresChecks.ClientAdoptedUninstalled.Format("ledger-early", "billing"), uninstalled.Message);
        await OwnerScalarAsync(db, LeveeSchema.Modules([new ApiAccessModule()], "billing"));

        // No token yet, so the provider holds no copy: the other schema's row alone holds the id.
        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-sync", secret, ["integration"]));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-sync", secret, ["integration"], schema: "billing"));
        Assert.Equal(PostgresChecks.ClientAdoptedElsewhere.Format("ledger-sync", "a registered client's row in public.levee_registered_client"), refused.Message);

        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-audit", secret, ["integration"], schema: "billing"));
        // The two schemas' clients share the provider: one never adopts an id under the other's leads, nor does the other take a
        // lead an id adopted in the first starts with.
        await OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("billing_") }, "billing"));
        await Assert.ThrowsAsync<ArgumentException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "billing_aaaaaaaaaaaaaaaa", secret, ["integration"]));
        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "partner_sync", secret, ["integration"]));
        var taken = await Assert.ThrowsAsync<PostgresException>(() => OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("partner_") }, "billing")));
        Assert.Contains("The adopted client partner_sync", taken.MessageText, StringComparison.Ordinal);
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-audit", secret, ["integration"]));
        Assert.Equal(PostgresChecks.ClientAdoptedElsewhere.Format("ledger-audit", "a registered client's row in billing.levee_registered_client"), refused.Message);
        // The Tool's save looks where an adoption does.
        await using var source = NpgsqlDataSource.Create(db.Owner);
        var tools = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.ScopedClientAsync(source, "ledger-audit", "x", "acme:live", ["integration"], Ct));
        Assert.Equal(IdentitySetupChecks.ClientRegistered.Format("ledger-audit"), tools.Message);

        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from public.levee_registered_client where client_id in ('ledger-sync', 'ledger-audit')"));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from billing.levee_registered_client where client_id in ('ledger-sync', 'ledger-audit')"));
    }

    /// <summary>
    /// The identity provider's store answers an adoption from any schema of the database, one that composes no sign-in too; a store
    /// from before it could answer refuses the adoption, writing nothing, until the owner's setup has migrated it.
    /// </summary>
    [Fact]
    public async Task An_adoption_asks_the_identity_store_and_one_from_before_it_answers_is_refused_until_its_set_up()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, "create schema billing; " + LeveeSchema.Create("billing"));
        await OwnerScalarAsync(db, LeveeSchema.Modules([new ApiAccessModule()], "billing"));
        await OwnerScalarAsync(db, $"""
            drop function identity.{IdentitySchema.ClientHeld}(text, uuid, text);
            delete from identity.{IdentitySchema.UsersHistory} where "MigrationId" = '20261218000000_ClientHeld';
            """);
        const string secret = "an-existing-secret-of-the-other-providers-0123456789";

        var older = await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-sync", secret, ["integration"], schema: "billing"));
        Assert.Equal(PostgresChecks.ClientAdoptedStoreOlder.Format("ledger-sync"), older.Message);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from billing.levee_registered_client"));

        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.MigrateAsync(source, Ct);
        }
        var application = await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "web", secret, ["integration"], schema: "billing"));
        Assert.Equal(PostgresChecks.ClientAdoptedElsewhere.Format("web", "an application of the identity provider's that the Tool or a third party registered"), application.Message);
        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "ledger-sync", secret, ["integration"], schema: "billing"));
    }

    [Fact]
    public async Task A_client_issued_for_a_hand_over_is_let_in_only_by_its_hand_over_write()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var held = (await dispatcher.SendAsync(new IssueHeldProbeClient(Guid.CreateVersion7(), "acme:live", ["integration"]), ada, Ct)).Value;

        Assert.Equal(ProbeClientState.AwaitingHandOver, (await ListedAsync(app, ada, "acme:live", held.ClientId)).State);
        // Its secret right or not, nothing is handed to the provider and nothing activates; a wrong one is told no more.
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, held.ClientId, held.Secret[..^2] + "zz")));
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(await ClientTokenAsync(http, held.ClientId, held.Secret)));
        Assert.Null(await CopyAsync(db, held.ClientId));
        // Not even through a Host from before, whose activation finds nothing let in.
        Assert.Equal(0L, await AsClientsUnitAsync(db, $"select count(*) from levee_registered_client_activate('{held.ClientId}')"));

        // Another scope's write lets in nothing of this one's.
        Assert.False((await dispatcher.SendAsync(new HandOverProbeClient(held.Id, "acme:test"), new Person(await OwnerOfAsync(db, "acme")), Ct)).Value);
        Assert.True((await dispatcher.SendAsync(new HandOverProbeClient(held.Id, "acme:live"), ada, Ct)).Value);
        Assert.False((await dispatcher.SendAsync(new HandOverProbeClient(held.Id, "acme:live"), ada, Ct)).Value);
        var listed = await ListedAsync(app, ada, "acme:live", held.ClientId);
        Assert.Equal(ProbeClientState.Pending, listed.State);
        Assert.Null(listed.ActivatedAt);

        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, held.ClientId, held.Secret)).Status);
        Assert.Equal(ProbeClientState.Active, (await ListedAsync(app, ada, "acme:live", held.ClientId)).State);

        // One revoked before its hand-over is never let in.
        var never = (await dispatcher.SendAsync(new IssueHeldProbeClient(Guid.CreateVersion7(), "acme:live", ["integration"]), ada, Ct)).Value;
        Assert.True((await dispatcher.SendAsync(new RevokeProbeClient(never.Id, "acme:live"), ada, Ct)).Value);
        Assert.False((await dispatcher.SendAsync(new HandOverProbeClient(never.Id, "acme:live"), ada, Ct)).Value);
        Assert.Equal(ProbeClientState.Revoked, (await ListedAsync(app, ada, "acme:live", never.ClientId)).State);

        // A client listed as 0.11.0 constructed it was let in as it was issued.
        Assert.Equal(RegisteredClientState.Pending, new RegisteredClient(Guid.Empty, "c", ["a"], "s", DateTimeOffset.UnixEpoch, null, null).State);
        // A write registers only an id Levee made, even reaching the function itself.
        await using var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await appRole.OpenAsync(Ct);
        await using (var forged = new NpgsqlCommand("""
            select set_config('levee.scope', 'acme:live', false), set_config('levee.subject', 'ada', false);
            select levee_registered_client_issue(gen_random_uuid(), 'billing-forged', sha256('x'::bytea), array['integration'], true)
            """, appRole))
        {
            Assert.Equal(PostgresErrorCodes.InvalidParameterValue, (await Assert.ThrowsAsync<PostgresException>(() => forged.ExecuteScalarAsync(Ct))).SqlState);
        }
    }

    [Fact]
    public async Task A_token_asked_with_scope_carries_those_words_alone_and_nothing_it_wasnt_registered_for()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");

        var narrowed = await ScopedTokenAsync(http, issued.ClientId, issued.Secret, "integration");
        Assert.Equal(HttpStatusCode.OK, narrowed.Status);
        var token = narrowed.Body.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        var dropped = await SendAsync(http, "identity.whoami", new { }, token);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (dropped.Status, Code(dropped.Body)));
        // Asking for none, it carries every word, as before.
        var whole = (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Body.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, whole)).Status);

        // A word no operation declares is no scope; one another client may have isn't this one's; OpenID Connect's mint nothing here.
        var unknown = (await ScopedTokenAsync(http, issued.ClientId, issued.Secret, "no-such-word")).Body;
        Assert.Equal("invalid_scope", ErrorOf(unknown));
        Assert.Equal("invalid_request", ErrorOf((await ScopedTokenAsync(http, issued.ClientId, issued.Secret, "anywhere")).Body));
        var openid = await ScopedTokenAsync(http, issued.ClientId, issued.Secret, "openid integration");
        Assert.False(openid.Body.TryGetProperty("id_token", out _));
        Assert.False(openid.Body.TryGetProperty("access_token", out _));
        // Levee's own refusal names no OpenIddict page; OpenIddict's own keeps the one about it.
        Assert.Equal(("invalid_scope", "The client asked for an access word it wasn't registered for."),
            (ErrorOf(openid.Body), openid.Body.GetProperty("error_description").GetString()));
        Assert.False(openid.Body.TryGetProperty("error_uri", out _));
        Assert.EndsWith("ID2052", unknown.GetProperty("error_uri").GetString(), StringComparison.Ordinal);

        // The Tool's clients narrow alike, its scope's and the platform's.
        var tool = await ScopedTokenAsync(http, "acme-live", "acme-live-secret", "integration");
        Assert.Equal(HttpStatusCode.OK, tool.Status);
        var toolDropped = await SendAsync(http, "identity.whoami", new { }, tool.Body.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, toolDropped.Status);
        Assert.Equal(HttpStatusCode.OK, (await ScopedTokenAsync(http, "backoffice", "backoffice-secret", "signed-in")).Status);

        // Discovery lists what a connector may ask for, never every access word.
        var discovery = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(".well-known/openid-configuration", Ct));
        Assert.DoesNotContain("integration", discovery.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()));
    }

    [Fact]
    public async Task A_copy_made_before_its_words_were_scopes_is_brought_up_to_them_by_its_next_token()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");
        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Status);
        // As 0.11.0 made it: the token endpoint and the grant alone.
        await OwnerScalarAsync(db, $"""update identity."OpenIddictApplications" set "Permissions" = '["ept:token","gt:client_credentials"]' where "ClientId" = '{issued.ClientId}'""");

        var both = await Task.WhenAll(ScopedTokenAsync(http, issued.ClientId, issued.Secret, "integration"), ScopedTokenAsync(http, issued.ClientId, issued.Secret, "integration"));
        Assert.All(both, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
        Assert.Contains("scp:integration", await PermissionsAsync(db, issued.ClientId), StringComparison.Ordinal);
        Assert.Contains("scp:signed-in", await PermissionsAsync(db, issued.ClientId), StringComparison.Ordinal);
    }

    private async Task OrganizationsAsync(Database db, params (string Project, string Organization)[] projects)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await using var setup = new NpgsqlCommand($"""
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            {string.Concat(projects.Select(p => $"insert into projects values ('{p.Project}', '{p.Organization}');"))}
            """, owner, transaction);
        await setup.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private async Task OrgMemberAsync(Database db, string organization, string subject, string role) =>
        await OwnerScalarAsync(db, $"""
            select set_config('levee.platform', 'on', false);
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{organization}', '{subject}', array['{role}'])
            """);

    [Fact]
    public async Task An_organizations_client_reaches_each_project_under_it_that_a_call_names_and_no_other()
    {
        var db = await DatabaseAsync();
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "other-org"), ("dust", "suspended-org"));
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        await using var app = await HostAsync(db, methods: m => m.Passwords().AdmitsParentClients(a => new AdmitOrgClient(a.Parent)));
        using var http = Client(app);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var ivy = new Person($"ivy-{Guid.CreateVersion7():N}");
        var hal = new Person($"hal-{Guid.CreateVersion7():N}");
        await OrgMemberAsync(db, "acme-org", ivy.Subject, "owner");
        await OrgMemberAsync(db, "suspended-org", ivy.Subject, "owner");
        await OrgMemberAsync(db, "acme-org", hal.Subject, "inviter");

        // Registered at the organization's level by its member, within what their roles there grant.
        var org = (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "acme-org", ["integration", "signed-in"]), ivy, Ct)).Value;
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "acme-org", ["integration"]), hal, Ct)).Error?.Code);
        Assert.Equal(LeveeErrors.NotAMember, (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "other-org", ["integration"]), ivy, Ct)).Error?.Code);
        Assert.Equal([$"{org.ClientId}:Pending"], (await dispatcher.SendAsync(new ListOrgProbeClients("acme-org"), ivy, Ct)).Value);

        var issued = await ClientTokenAsync(http, org.ClientId, org.Secret);
        Assert.Equal(HttpStatusCode.OK, issued.Status);
        var token = issued.Body.GetProperty("access_token").GetString()!;
        var who = await SendAsync(http, "identity.whoami", new { }, token);
        Assert.Equal($"OrgIntegration:{org.ClientId}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");
        // A project under its organization, in any of its modes; another organization's project is refused before anything's read.
        Assert.Equal("rocket:live", (await SendAsync(http, "identity.tenant_read", new { scope = "rocket:live" }, token)).Body.GetString());
        var other = await SendAsync(http, "identity.tenant_read", new { scope = "comet" }, token);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.ParentElsewhere), (other.Status, Code(other.Body)));
        // Its words alone, whatever the policy grants.
        var ungranted = await SendAsync(http, "identity.any_read", new { scope = "rocket" }, token);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (ungranted.Status, Code(ungranted.Body)));
        // A resource server is told its organization.
        var told = await IntrospectAsync(http, resource, "rs-secret", token);
        Assert.Equal("acme-org", told.Body.GetProperty(LeveeClaims.Parent).GetString());
        Assert.Equal("parent_client", told.Body.GetProperty(LeveeClaims.Caller).GetString());

        // The app's admission is asked at the client's own organization: a suspended one's client gets no token.
        var suspended = (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "suspended-org", ["integration"]), ivy, Ct)).Value;
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(await ClientTokenAsync(http, suspended.ClientId, suspended.Secret)));
        Assert.Equal([$"{suspended.ClientId}:Pending"], (await dispatcher.SendAsync(new ListOrgProbeClients("suspended-org"), ivy, Ct)).Value);

        // A Host from before never sees an organization's client.
        Assert.Equal(0L, await AsClientsUnitAsync(db, $"select count(*) from levee_registered_client_resolve('{org.ClientId}')"));
        // Revoked at its level, its token stops at once.
        Assert.True((await dispatcher.SendAsync(new RevokeOrgProbeClient(org.Id, "acme-org"), ivy, Ct)).Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
    }

    /// <summary>Each function a Host reaches registered clients through, its execute taken from the runtime role, keeps the Host from starting.</summary>
    [Theory]
    [InlineData("levee_registered_client_find(text)", "select count(*) from levee_registered_client_find('none')")]
    [InlineData("levee_registered_client_take(text)", "select count(*) from levee_registered_client_take('none')")]
    [InlineData("levee_registered_client_live(uuid)", "select levee_registered_client_live(gen_random_uuid())")]
    [InlineData("levee_registered_client_found(text)", "select count(*) from levee_registered_client_found('none')")]
    [InlineData("levee_registered_client_take(text, text[], integer)", "select count(*) from levee_registered_client_take('none', array['integration'], 0)")]
    [InlineData("levee_registered_client_live(uuid, integer)", "select levee_registered_client_live(gen_random_uuid(), 0)")]
    [InlineData("levee_registered_client_change(uuid, text[], text[])", "select levee_registered_client_change(gen_random_uuid(), array['integration'], array[]::text[])")]
    [InlineData("levee_registered_client_admin_change(text, text, uuid, text[], text[])",
        "select levee_registered_client_admin_change('acme:live', null, gen_random_uuid(), array['integration'], array[]::text[])")]
    [InlineData("levee_registered_client_listed()", "select count(*) from levee_registered_client_listed()")]
    [InlineData("levee_registered_client_hand_over(uuid)", "select levee_registered_client_hand_over(gen_random_uuid())")]
    [InlineData("levee_registered_client_revoke(uuid)", "select levee_registered_client_revoke(gen_random_uuid())")]
    [InlineData("levee_registered_client_issue(uuid, text, bytea, text[], boolean)",
        "select levee_registered_client_issue(gen_random_uuid(), 'none', sha256('x'::bytea), array['integration'], true)")]
    public async Task A_Host_whose_role_cant_run_a_client_function_it_calls_doesnt_start(string function, string call)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db, $"revoke execute on function {function} from app");
        await using (var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString))
        {
            await appRole.OpenAsync(Ct);
            await using var refused = new NpgsqlCommand(call, appRole);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => refused.ExecuteScalarAsync(Ct))).SqlState);
        }

        var unstarted = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db));
        Assert.Contains(PostgresChecks.ModuleUngranted.Format("api_access", $"public.{function}"), unstarted.Message, StringComparison.Ordinal);

        await OwnerAsync(db, $"grant execute on function {function} to app");
        await using var started = await HostAsync(db);
    }
}
