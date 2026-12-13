using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The app's credential leads: what its Host declares is what the owner wrote, a client and a key issued under the current one
/// and read under a retired one too, and the owner refused a change that would strand a client or misread an adopted one.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The Sample's leads after it moved off them: fresh ones issued, the Sample's still read.</summary>
    private static readonly CredentialLeads Moved = new()
    {
        RegisteredClients = new("fresh_", "sample_"),
        ThirdPartyClients = new("freshc_", "samplec_"),
        ApiKeys = new("freshk_", "samplek_"),
    };

    private static async Task<PostgresException> OwnerRefusedAsync(Database db, string sql,
        System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(isolation, Ct);
        await using var command = new NpgsqlCommand(sql, owner, transaction);
        return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_client_and_a_key_issued_before_the_app_moved_off_its_leads_keep_working_and_new_ones_carry_its_new_leads()
    {
        var db = await DatabaseAsync();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        IssuedProbeClient before;
        IssuedProbeKey key;
        await using (var app = await HostAsync(db))
        {
            before = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");
            key = (await IssueAsync(app, ada, "acme:live", "signed-in", "integration")).Value;
            Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(Client(app), before.ClientId, before.Secret)).Status);
        }
        await OwnerAsync(db, LeveeSchema.CredentialLeads(Moved));
        // Rerun, as a deploy reruns it: nothing moves.
        await OwnerAsync(db, LeveeSchema.CredentialLeads(Moved));

        await using var moved = await HostAsync(db, levee: o => o.CredentialLeads(Moved));
        using var http = Client(moved);
        var after = await RegisterAsync(moved, ada, "acme:live", "signed-in", "integration");
        Assert.StartsWith("fresh_", after.ClientId, StringComparison.Ordinal);
        Assert.StartsWith("fresh_", after.Secret, StringComparison.Ordinal);
        Assert.StartsWith("freshk_", (await IssueAsync(moved, ada, "acme:live", "signed-in", "integration")).Value.Key, StringComparison.Ordinal);
        foreach (var client in new[] { before, after })
        {
            var token = (await ClientTokenAsync(http, client.ClientId, client.Secret)).Body.GetProperty("access_token").GetString();
            // Its subject is its id, whichever lead it was made under: the row says it was made, not its spelling.
            Assert.Equal($"Integration:{client.ClientId}", $"{(await SendAsync(http, "identity.whoami", new { }, token)).Body.GetProperty("kind")}:"
                + (await SendAsync(http, "identity.whoami", new { }, token)).Body.GetProperty("subject").GetString());
        }
        Assert.Equal("Integration", (await SendAsync(http, "identity.whoami", new { }, key.Key)).Body.GetProperty("kind").GetString());

        // A write registers a client under the issued lead alone, never a retired one.
        await using var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await appRole.OpenAsync(Ct);
        await using var tx = await appRole.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', 'acme:live', true), set_config('levee.subject', 'ada', true)", appRole, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var retired = new NpgsqlCommand(
            "select levee_registered_client_issue(gen_random_uuid(), 'sample_' || repeat('a', 16), sha256('x'::bytea), array['integration'], true)", appRole, tx);
        Assert.Equal("22023", (await Assert.ThrowsAsync<PostgresException>(() => retired.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task A_Host_whose_leads_arent_the_databases_doesnt_start_and_says_the_owners_migration_that_makes_them_so()
    {
        var db = await DatabaseAsync();
        var differ = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, levee: o => o.CredentialLeads(Moved)));
        Assert.Contains(PostgresChecks.CredentialLeadsDiffer.Format(Moved.Declared(), "public", Sample.Adapters.SampleCredentials.Leads.Declared()),
            differ.Message, StringComparison.Ordinal);
        Assert.Contains($"migrationBuilder.Sql(LeveeSchema.CredentialLeads({Moved.Declared()}, \"public\"))", differ.Message, StringComparison.Ordinal);

        // Retired in another order is the same leads.
        await OwnerAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("fresh_", "sample_", "older_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_"),
        }));
        await using (await HostAsync(db, levee: o => o.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("fresh_", "older_", "sample_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_"),
        })))
        {
        }
        // Declared on one side alone, either way, differs.
        await OwnerAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("fresh_", "sample_", "older_"), ApiKeys = new("samplek_") }));
        Assert.Contains("ThirdPartyClients = new(\"samplec_\")", (await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, levee: o => o.CredentialLeads(
            new CredentialLeads { RegisteredClients = new("fresh_", "older_", "sample_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_") })))).Message,
            StringComparison.Ordinal);

        // A database with none, and a Host reading keys that declares none: each refused, with the declaration it lacks.
        await OwnerAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads()));
        var undeclared = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, levee: o => o.CredentialLeads(new CredentialLeads())));
        Assert.Contains(CredentialLeadChecks.UndeclaredAtStart.Format("reads API keys (AddLeveeApiKeys)", "api_key", "ApiKeys"), undeclared.Message, StringComparison.Ordinal);

        await OwnerAsync(db, "revoke execute on function levee_credential_leads() from app");
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db));
        Assert.Contains(PostgresChecks.CredentialLeadsNotInstalled.Format("public"), unread.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lead_that_starts_the_one_a_client_was_made_under_doesnt_keep_it()
    {
        var db = await DatabaseAsync();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var live = new CredentialLeads { RegisteredClients = new("sample_live_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_") };
        await OwnerAsync(db, LeveeSchema.CredentialLeads(live));
        await using (var app = await HostAsync(db, levee: o => o.CredentialLeads(live)))
        {
            Assert.StartsWith("sample_live_", (await RegisterAsync(app, ada, "acme:live", "integration")).ClientId, StringComparison.Ordinal);
        }

        // sample_ starts sample_live_, so the client's id is shaped under neither: it's refused, and so is sample_ beside it.
        var shorter = await OwnerRefusedAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("sample_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_"),
        }));
        Assert.Contains("was made under a lead these credential leads drop", shorter.Message, StringComparison.Ordinal);
        await OwnerAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("fresh_", "sample_live_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_"),
        }));
    }

    [Fact]
    public async Task The_owner_never_drops_a_lead_a_client_was_made_under_nor_takes_one_an_adopted_id_starts_with()
    {
        var db = await DatabaseAsync();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        await using (var app = await HostAsync(db))
        {
            var revoked = await RegisterAsync(app, ada, "acme:live", "integration");
            Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeClient(revoked.Id, "acme:live"), ada, Ct)).Value);
        }
        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "portal_sync", "portal-secret", ["integration"]));

        // Dropped, even with its one client revoked: an id a row held is its for good, and so is the lead it's read under.
        var dropped = await OwnerRefusedAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("fresh_"), ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_"),
        }));
        Assert.Contains("was made under a lead these credential leads drop", dropped.Message, StringComparison.Ordinal);
        var adopted = await OwnerRefusedAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads
        {
            RegisteredClients = new("sample_"), ThirdPartyClients = new("portal_"), ApiKeys = new("samplek_"),
        }));
        Assert.Contains("The adopted client portal_sync starts with one of these credential leads", adopted.Message, StringComparison.Ordinal);
        // Above read committed, a change of the leads could miss a client committed while it waited.
        var isolated = await OwnerRefusedAsync(db, LeveeSchema.CredentialLeads(Moved), System.Data.IsolationLevel.RepeatableRead);
        Assert.Equal("25001", isolated.SqlState);
        Assert.Equal(3L, await OwnerScalarAsync(db, "select count(*) from levee_credential_lead"));

        // The owner adopts no id under a lead of the app's, of any kind.
        foreach (var lead in new[] { "sample_sync", "samplek_sync", "samplec_sync" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => AdoptAsync(db, "acme:live", Guid.CreateVersion7(), lead, "s", ["integration"]));
        }
    }

    [Fact]
    public async Task A_client_registered_at_connect_register_carries_the_apps_lead_and_a_Host_that_registers_them_declares_one()
    {
        var db = await DatabaseAsync();
        await using (var app = await ThirdPartyHostAsync(db, registration: true))
        {
            using var http = Connector(app);
            using var registered = await http.PostAsync("connect/register",
                JsonContent.Create(new { client_name = "Registered CLI", redirect_uris = new[] { "http://127.0.0.1:40001/cb" } }), Ct);
            Assert.StartsWith("samplec_", (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString(), StringComparison.Ordinal);
        }
        await OwnerAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("sample_"), ApiKeys = new("samplek_") }));
        var undeclared = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db,
            identity: o => o.ThirdPartyClients(t => t.DynamicRegistration()),
            levee: o => o.CredentialLeads(new CredentialLeads { RegisteredClients = new("sample_"), ApiKeys = new("samplek_") })));
        Assert.Contains(CredentialLeadChecks.UndeclaredAtStart.Format("registers clients at connect/register (DynamicRegistration())", "third_party_client", "ThirdPartyClients"),
            undeclared.Message, StringComparison.Ordinal);
    }
}
