using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.ApiAccess;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The app's credential leads: what its Host declares is what the owner wrote, a client and a key issued under the current one
/// and read under a retired one too, a key under its own lead alone, and the owner refused a change that would strand a client or
/// a key or misread an adopted one, whichever of two owners' transactions commits first.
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
        // A Tool writing a copy of its own puts the old ones back on every run: following the Fix never loops.
        Assert.Contains("where the Tool writes them, from the one declaration the Host composes with (<YourApp>Credentials.Leads), never a copy of its own",
            differ.Message, StringComparison.Ordinal);
        // A pipeline fixture from before 0.15.0 writes none, so every pipeline test fails here until it does.
        Assert.Contains("LeveePostgresOptions.Sql = LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads, \"public\")", differ.Message, StringComparison.Ordinal);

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
        Assert.Contains(CredentialLeadChecks.UndeclaredAtStart.Format("reads API keys (o.ApiKeys() in AddLeveeHost)", "api_key", "ApiKeys"), undeclared.Message, StringComparison.Ordinal);

        await OwnerAsync(db, "revoke execute on function levee_credential_leads() from app");
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db));
        Assert.Contains(PostgresChecks.ModuleUngranted.Format("api_access", "public.levee_credential_leads()"), unread.Message, StringComparison.Ordinal);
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
        Assert.Contains(CredentialLeadChecks.UndeclaredAtStart.Format("registers clients at /connect/register (DynamicRegistration())", "third_party_client", "ThirdPartyClients"),
            undeclared.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_is_read_under_the_lead_it_was_issued_under_alone_and_the_owner_keeps_that_lead_while_it_lives()
    {
        var db = await DatabaseAsync();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        IssuedProbeKey before;
        await using (var app = await HostAsync(db))
        {
            before = (await IssueAsync(app, ada, "acme:live", "signed-in", "integration")).Value;
        }
        await OwnerAsync(db, LeveeSchema.CredentialLeads(Moved));
        await using var moved = await HostAsync(db, levee: o => o.CredentialLeads(Moved));
        using var http = Client(moved);
        var after = (await IssueAsync(moved, ada, "acme:live", "signed-in", "integration")).Value;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, before.Key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, after.Key)).Status);
        // Its public id and secret under the other lead the app lists, either way, are no key: a lead names the key it was issued as.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, "freshk_" + before.Key["samplek_".Length..])).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, "samplek_" + after.Key["freshk_".Length..])).Status);

        // A write issues a key under the database's issued lead alone, never a retired one, even reaching the function itself.
        await using var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await appRole.OpenAsync(Ct);
        foreach (var lead in new[] { "samplek_", "otherk_" })
        {
            await using var tx = await appRole.BeginTransactionAsync(Ct);
            await using var issue = new NpgsqlCommand($"""
                select set_config('levee.scope', 'acme:live', true), set_config('levee.subject', 'ada', true);
                select levee_api_key_issue(gen_random_uuid(), '{lead}', 'aaaaaaaaaaaaaaaa', sha256('x'::bytea), array['integration'], null);
                """, appRole, tx);
            Assert.Equal("22023", (await Assert.ThrowsAsync<PostgresException>(() => issue.ExecuteNonQueryAsync(Ct))).SqlState);
        }

        // The owner never drops the lead a live key was issued under; once it's revoked, the lead may go.
        var keeps = new CredentialLeads { RegisteredClients = Moved.RegisteredClients, ThirdPartyClients = Moved.ThirdPartyClients, ApiKeys = new("freshk_") };
        var dropped = await OwnerRefusedAsync(db, LeveeSchema.CredentialLeads(keeps));
        Assert.Equal("23514", dropped.SqlState);
        Assert.Contains($"The API key {before.Prefix} was issued under the lead samplek_", dropped.MessageText, StringComparison.Ordinal);
        Assert.Contains("ApiKeys' Retired (new(\"<your-lead>k_\", \"samplek_\"))", dropped.Hint, StringComparison.Ordinal);
        Assert.True((await moved.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeKey(before.Id, "acme:live"), ada, Ct)).Value);
        await OwnerAsync(db, LeveeSchema.CredentialLeads(keeps));
    }

    [Fact]
    public async Task Issuing_a_kind_the_app_declares_no_lead_for_is_refused_with_the_declaration_and_the_owners_migration()
    {
        var db = await DatabaseAsync();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        // A Host that issues keys and reads none (no AddLeveeApiKeys), so its start asks for no lead of theirs.
        var clientsOnly = new CredentialLeads { RegisteredClients = new("sample_"), ThirdPartyClients = new("samplec_") };
        await OwnerAsync(db, LeveeSchema.CredentialLeads(clientsOnly));
        await using (var app = await HostAsync(db, levee: o => o.CredentialLeads(clientsOnly), apiKeys: false))
        {
            var keys = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueUndeclaredCredential("acme:live", Key: true), ada, Ct)).Value;
            Assert.Equal(CredentialLeadChecks.Undeclared.Format("IApiKeys", "api_key", "ApiKeys"), keys);
            Assert.Contains("o.CredentialLeads(<YourApp>Credentials.Leads), public static CredentialLeads Leads { get; } = new CredentialLeads { ApiKeys = new(\"<your-lead>_\") }", keys, StringComparison.Ordinal);
            Assert.Contains("migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new(\"<your-lead>_\") }))", keys, StringComparison.Ordinal);
        }

        var keysOnly = new CredentialLeads { ThirdPartyClients = new("samplec_"), ApiKeys = new("samplek_") };
        await OwnerAsync(db, LeveeSchema.CredentialLeads(keysOnly));
        await using (var app = await HostAsync(db, levee: o => o.CredentialLeads(keysOnly)))
        {
            var clients = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueUndeclaredCredential("acme:live", Key: false), ada, Ct)).Value;
            Assert.Equal(CredentialLeadChecks.Undeclared.Format("IRegisteredClients", "registered_client", "RegisteredClients"), clients);
            Assert.Contains("o.CredentialLeads(<YourApp>Credentials.Leads), public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new(\"<your-lead>_\") }", clients, StringComparison.Ordinal);
            Assert.Contains("migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new(\"<your-lead>_\") }))", clients, StringComparison.Ordinal);
        }
        Assert.Equal(0L, await OwnerScalarAsync(db, "select (select count(*) from levee_api_key) + (select count(*) from levee_registered_client)"));
    }

    /// <summary>An owner's connection in a transaction at read committed, its backend's id, for another to see it wait.</summary>
    private sealed class OwnerTransaction : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;

        private OwnerTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction, int pid) =>
            (_connection, Transaction, Pid) = (connection, transaction, pid);

        public NpgsqlTransaction Transaction { get; }

        public int Pid { get; }

        public static async Task<OwnerTransaction> BeginAsync(Database db)
        {
            var connection = new NpgsqlConnection(db.Owner);
            await connection.OpenAsync(Ct);
            await using var pid = new NpgsqlCommand("select pg_backend_pid()", connection);
            var id = (int)(await pid.ExecuteScalarAsync(Ct))!;
            return new(connection, await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct), id);
        }

        public async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, _connection, Transaction);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public Task<bool> AdoptAsync(string clientId) => LeveeOwner.AdoptClientAsync(Transaction, "acme:live", Guid.CreateVersion7(), clientId,
            SHA256.HashData(Encoding.UTF8.GetBytes("an-existing-secret")), ["integration"], Ct);

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>
    /// Until the backend <paramref name="pid"/> waits on the leads' advisory lock, by its key (a bigint's, its high half the
    /// lock's classid, its low its objid): what this asserts is that it waits there, not on the modules' lock or an id's.
    /// </summary>
    private static async Task WaitsOnLeadsAsync(Database db, int pid)
    {
        for (var tries = 0; tries < 300; tries++)
        {
            if (await OwnerScalarAsync(db, $"""
                    select count(*) from pg_locks where pid = {pid} and locktype = 'advisory' and not granted and objsubid = 1
                      and ((classid::bigint << 32) | objid::bigint) = hashtextextended('levee_credential_leads', 0)
                    """) is 1L)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail($"The owner's transaction {pid} never waited on the leads' lock.");
    }

    [Fact]
    public async Task An_adoption_and_a_schemas_first_leads_in_flight_wait_for_each_other_whichever_starts_first()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, "create schema billing; " + LeveeSchema.Create("billing"));

        // A migration that makes a schema and writes its first leads, uncommitted, has a table no adoption could see: the adoption
        // waits for it, then refuses an id under its lead.
        await using (var install = await OwnerTransaction.BeginAsync(db))
        await using (var adopter = await OwnerTransaction.BeginAsync(db))
        {
            await install.RunAsync("create schema portal; " + LeveeSchema.Create("portal") + LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("portal_") }, "portal"));
            var adopting = adopter.AdoptAsync("portal_sync");
            await WaitsOnLeadsAsync(db, adopter.Pid);
            await install.Transaction.CommitAsync(Ct);
            Assert.Contains("portal_", (await Assert.ThrowsAsync<ArgumentException>(() => adopting)).Message, StringComparison.Ordinal);
        }

        // An adoption uncommitted, whose id a schema's first leads would start: the migration waits for it, then refuses that lead.
        await using (var adopter = await OwnerTransaction.BeginAsync(db))
        await using (var install = await OwnerTransaction.BeginAsync(db))
        {
            Assert.True(await adopter.AdoptAsync("partner_sync"));
            var installing = install.RunAsync("create schema partner; " + LeveeSchema.Create("partner")
                + LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("partner_") }, "partner"));
            await WaitsOnLeadsAsync(db, install.Pid);
            await adopter.Transaction.CommitAsync(Ct);
            Assert.Contains("The adopted client partner_sync", (await Assert.ThrowsAsync<PostgresException>(() => installing)).MessageText, StringComparison.Ordinal);
        }

        // Two adopting two ids each, in opposite order: the second waits before reserving either, so neither waits on the other's.
        await using (var first = await OwnerTransaction.BeginAsync(db))
        await using (var second = await OwnerTransaction.BeginAsync(db))
        {
            Assert.True(await first.AdoptAsync("bulk-a"));
            var reserving = second.AdoptAsync("bulk-b");
            await WaitsOnLeadsAsync(db, second.Pid);
            Assert.True(await first.AdoptAsync("bulk-b"));
            await first.Transaction.CommitAsync(Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reserving);
        }

        // An upgrade and a write of the leads in one migration take the lock before the upgrade locks the tables another schema's
        // write of its leads scans: that one waits, never holding the lock while it waits on the tables.
        await using (var migration = await OwnerTransaction.BeginAsync(db))
        await using (var other = await OwnerTransaction.BeginAsync(db))
        {
            await migration.RunAsync(PostgresFixture.SchemaUpgrade);
            var billing = other.RunAsync(LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("billing_") }, "billing"));
            await WaitsOnLeadsAsync(db, other.Pid);
            await migration.RunAsync(LeveeSchema.CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
            await migration.Transaction.CommitAsync(Ct);
            await billing;
            await other.Transaction.CommitAsync(Ct);
        }
        Assert.Equal("billing_", await OwnerScalarAsync(db, "select lead from billing.levee_credential_lead"));
    }

    /// <summary>A schema of Levee's own, made and committed, its API access not installed: what a migration of another app's starts from.</summary>
    private static Task<object?> SchemaAsync(Database db, string schema) => OwnerScalarAsync(db, $"create schema {schema}; " + LeveeSchema.Create(schema));

    private static Task<object?> InstalledAsync(Database db, string schema) =>
        OwnerScalarAsync(db, $"select version from {schema}.levee_module where name = 'api_access'");

    [Fact]
    public async Task A_migration_that_writes_its_leads_and_another_schemas_install_take_the_leads_lock_first_whichever_starts_first()
    {
        var db = await DatabaseAsync();
        foreach (var schema in new[] { "ledger", "billing", "ledger2", "billing2" })
        {
            await SchemaAsync(db, schema);
        }
        var leads = new CredentialLeads { RegisteredClients = new("ledger_") };

        // A migration from before the module (an upgrade, then the leads, which install API access) in flight: the Tool's install in
        // another schema waits on the leads' lock, holding nothing the migration's DDL waits on.
        await using (var migration = await OwnerTransaction.BeginAsync(db))
        await using (var tool = await OwnerTransaction.BeginAsync(db))
        {
            await migration.RunAsync(LeveeSchema.Upgrade("ledger") + LeveeSchema.CredentialLeads(leads, "ledger"));
            var installing = tool.RunAsync(LeveeSchema.Modules([new ApiAccessModule()], "billing"));
            await WaitsOnLeadsAsync(db, tool.Pid);
            await migration.Transaction.CommitAsync(Ct);
            await installing;
            await tool.Transaction.CommitAsync(Ct);
        }

        // The other way round: the Tool's install in flight, the migration waits on the leads' lock before its upgrade's DDL.
        await using (var tool = await OwnerTransaction.BeginAsync(db))
        await using (var migration = await OwnerTransaction.BeginAsync(db))
        {
            await tool.RunAsync(LeveeSchema.Modules([new ApiAccessModule()], "billing2"));
            var migrating = migration.RunAsync(LeveeSchema.Upgrade("ledger2") + LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("ledger2_") }, "ledger2"));
            await WaitsOnLeadsAsync(db, migration.Pid);
            await tool.Transaction.CommitAsync(Ct);
            await migrating;
            await migration.Transaction.CommitAsync(Ct);
        }

        foreach (var schema in new[] { "ledger", "billing", "ledger2", "billing2" })
        {
            Assert.Equal(ApiAccessSchema.Version, await InstalledAsync(db, schema));
        }
        Assert.Equal("ledger_", await OwnerScalarAsync(db, "select lead from ledger.levee_credential_lead"));
    }

    [Fact]
    public async Task An_adoption_and_an_install_of_API_access_wait_for_each_other_on_the_leads_lock_whichever_starts_first()
    {
        var db = await DatabaseAsync();
        await SchemaAsync(db, "portal");
        await SchemaAsync(db, "partner");

        // An install whose leads an id would start, uncommitted: the adoption waits for it, then refuses the id under its lead.
        await using (var install = await OwnerTransaction.BeginAsync(db))
        await using (var adopter = await OwnerTransaction.BeginAsync(db))
        {
            await install.RunAsync(LeveeSchema.Modules([new ApiAccessModule()], "portal") + LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("portal_") }, "portal"));
            var adopting = adopter.AdoptAsync("portal_sync");
            await WaitsOnLeadsAsync(db, adopter.Pid);
            await install.Transaction.CommitAsync(Ct);
            Assert.Contains("portal_", (await Assert.ThrowsAsync<ArgumentException>(() => adopting)).Message, StringComparison.Ordinal);
        }

        // An adoption uncommitted: the install waits on the leads' lock before its DDL, then its leads refuse the adopted id.
        await using (var adopter = await OwnerTransaction.BeginAsync(db))
        await using (var install = await OwnerTransaction.BeginAsync(db))
        {
            Assert.True(await adopter.AdoptAsync("partner_sync"));
            var installing = install.RunAsync(LeveeSchema.Modules([new ApiAccessModule()], "partner")
                + LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("partner_") }, "partner"));
            await WaitsOnLeadsAsync(db, install.Pid);
            await adopter.Transaction.CommitAsync(Ct);
            Assert.Contains("The adopted client partner_sync", (await Assert.ThrowsAsync<PostgresException>(() => installing)).MessageText, StringComparison.Ordinal);
        }
        Assert.Null(await InstalledAsync(db, "partner"));
    }

    [Fact]
    public async Task The_leads_entry_point_installs_API_access_where_it_isnt_and_is_refused_whole_before_its_registry_or_over_a_newer_release()
    {
        var db = await DatabaseAsync();

        // Before Levee's schema records modules: refused before anything is made.
        await SchemaAsync(db, "early");
        await OwnerScalarAsync(db, "drop table early.levee_module_function, early.levee_module_table, early.levee_module");
        var early = await Assert.ThrowsAsync<PostgresException>(() => OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("earlyk_") }, "early")));
        Assert.Contains("records no modules", early.MessageText, StringComparison.Ordinal);
        Assert.Equal(true, await OwnerScalarAsync(db, "select to_regclass('early.levee_credential_lead') is null"));

        // A first install that fails late, its leads refused by an adopted id in another schema: one statement, so nothing of it stays.
        await SchemaAsync(db, "late");
        await using (var adopter = await OwnerTransaction.BeginAsync(db))
        {
            Assert.True(await adopter.AdoptAsync("late_sync"));
            await adopter.Transaction.CommitAsync(Ct);
        }
        var late = await Assert.ThrowsAsync<PostgresException>(() => OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("late_") }, "late")));
        Assert.Contains("The adopted client late_sync", late.MessageText, StringComparison.Ordinal);
        Assert.Equal(true, await OwnerScalarAsync(db, "select to_regclass('late.levee_registered_client') is null"));
        Assert.Null(await InstalledAsync(db, "late"));

        // Installed where it isn't, then the leads alone; a newer release's install refused before the leads change.
        await SchemaAsync(db, "fresh");
        await OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("freshk_") }, "fresh"));
        Assert.Equal(ApiAccessSchema.Version, await InstalledAsync(db, "fresh"));
        Assert.Equal("freshk_", await OwnerScalarAsync(db, "select lead from fresh.levee_credential_lead"));
        await OwnerScalarAsync(db, "update fresh.levee_module set version = 99 where name = 'api_access'");
        var newer = await Assert.ThrowsAsync<PostgresException>(() => OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("newerk_") }, "fresh")));
        Assert.Contains("from a newer release", newer.MessageText, StringComparison.Ordinal);
        Assert.Equal("freshk_", await OwnerScalarAsync(db, "select lead from fresh.levee_credential_lead"));
    }

    [Fact]
    public async Task A_Host_declaring_leads_without_API_access_composed_doesnt_start_a_third_partys_lead_alone_too()
    {
        var thirdParty = new LeveeOptions().CredentialLeads(new CredentialLeads { ThirdPartyClients = new("samplec_") });
        // Refused before anything is read of the database: the leads' own table is the module's.
        await using var db = new Sample.Adapters.SampleDbContext(new DbContextOptionsBuilder<Sample.Adapters.SampleDbContext>().UseNpgsql().Options);

        var refused = await new ModulesAtStart(new ComposedModules([]), thirdParty).AtStartAsync(db, Ct);
        var none = await new ModulesAtStart(new ComposedModules([]), new LeveeOptions()).AtStartAsync(db, Ct);

        Assert.Equal([PostgresChecks.LeadsUncomposed.Format(thirdParty.Leads.Declared())], refused);
        Assert.Empty(none);
    }

    /// <summary>Until the backend <paramref name="pid"/> waits for a lock on <paramref name="table"/>.</summary>
    private static async Task WaitsOnTableAsync(Database db, int pid, string table)
    {
        for (var tries = 0; tries < 300; tries++)
        {
            if (await OwnerScalarAsync(db, $"select count(*) from pg_locks where pid = {pid} and locktype = 'relation' and relation = '{table}'::regclass and not granted") is 1L)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail($"The owner's transaction {pid} never waited on {table}.");
    }

    [Fact]
    public async Task A_first_install_over_an_earlier_releases_credentials_waits_for_a_write_issuing_one_and_never_deadlocks_it()
    {
        var db = await DatabaseAsync();
        await SchemaAsync(db, "legacy");
        // As an earlier release left it: API access's tables and its leads, and no record of the module.
        await OwnerScalarAsync(db, LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("legacyk_") }, "legacy")
            + "delete from legacy.levee_module_function where module = 'api_access'; delete from legacy.levee_module where name = 'api_access';");

        await using (var issuer = await OwnerTransaction.BeginAsync(db))
        await using (var install = await OwnerTransaction.BeginAsync(db))
        {
            // A key's issue as levee_api_key_issue makes it: its lead's row held, then the key inserted.
            await issuer.RunAsync("select from legacy.levee_credential_lead where kind = 'api_key' and issued for share");
            var installing = install.RunAsync(LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new("legacyk_") }, "legacy"));
            await WaitsOnTableAsync(db, install.Pid, "legacy.levee_credential_lead");
            await issuer.RunAsync("insert into legacy.levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by) "
                + "values (gen_random_uuid(), 'legacyk_', 'issuedbefore1234', sha256('x'::bytea), 'acme:live', array['integration'], 'ada')");
            await issuer.Transaction.CommitAsync(Ct);
            await installing;
            await install.Transaction.CommitAsync(Ct);
        }

        Assert.Equal(ApiAccessSchema.Version, await InstalledAsync(db, "legacy"));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from legacy.levee_api_key"));
    }

    /// <summary>
    /// The module's first version, as 0.17's first API access installed it, with a key issued then: an app's historical migration
    /// (LeveeSchema.CredentialLeads) installs this version over it, and the owner's install after it changes nothing; the key is kept,
    /// holding none, and authenticates as it did.
    /// </summary>
    [Fact]
    public async Task The_modules_first_version_with_its_keys_is_installed_over_by_a_historical_migration_and_its_keys_hold_none()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, """
            drop function levee_api_key_list();
            drop function levee_api_key_caller(text, text);
            drop function levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text);
            drop function levee_api_key_reach(text);
            alter table levee_api_key drop column holder;
            create or replace function levee_api_key_issue(p_id uuid, p_lead text, p_prefix text, p_hash bytea, p_access text[], p_expires timestamptz)
              returns void language plpgsql volatile security definer set search_path = public, pg_temp
              as $$
              declare v_scope text := public.levee_api_key_scope();
              begin
                insert into public.levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by, expires_at)
                  values (p_id, p_lead, p_prefix, p_hash, v_scope, p_access, current_setting('levee.subject', true), p_expires);
              end $$;
            create or replace function levee_api_key_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = public, pg_temp
              as $$
              begin
                update public.levee_api_key k set revoked_at = now() where k.id = p_id and k.scope_key = public.levee_api_key_scope() and k.revoked_at is null;
                return found;
              end $$;
            create or replace function levee_api_key_resolve(p_lead text, p_prefix text)
              returns table (id uuid, hash bytea, scope_key text, access text[], last_used_at timestamptz)
              language sql stable security definer set search_path = public, pg_temp
              as $$ select k.id, k.hash, k.scope_key, k.access, k.last_used_at from public.levee_api_key k
                    where public.levee_api_key_resolver() and k.prefix = p_prefix and k.lead = p_lead
                      and k.revoked_at is null and (k.expires_at is null or k.expires_at > now()) $$;
            create function levee_api_key_list()
              returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
                revoked_at timestamptz, last_used_at timestamptz)
              language sql stable security definer set search_path = public, pg_temp
              as $$ select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at from public.levee_api_key k
                    where not public.levee_platform() and public.levee_scope() <> '' and k.scope_key = public.levee_scope() $$;
            delete from levee_module_function where module = 'api_access' and function similar to '%(caller|issue\(uuid, text, text, bytea, text\[\], timestamptz, text)%';
            update levee_module set version = 1 where name = 'api_access';
            insert into levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'samplek_', 'bbbbbbbbbbbbbbbb', sha256('the-secret'::bytea), 'acme:live', array['signed-in'], 'ada');
            """);

        await OwnerScalarAsync(db, LeveeSchema.CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        Assert.Equal(ApiAccessSchema.Version, await InstalledAsync(db, "public"));
        var functions = await OwnerScalarAsync(db, "select string_agg(function, ';' order by function) from levee_module_function where module = 'api_access'");
        await PostgresFixture.ExecuteOnAsync(db.Owner, PostgresFixture.Modules + "\n" + LeveeSchema.Grants("app"));
        Assert.Equal(functions, await OwnerScalarAsync(db, "select string_agg(function, ';' order by function) from levee_module_function where module = 'api_access'"));
        Assert.Equal(DBNull.Value, await OwnerScalarAsync(db, "select holder from levee_api_key where prefix = 'bbbbbbbbbbbbbbbb'"));

        await using var app = await HostAsync(db);
        using var http = Client(app);
        var who = await SendAsync(http, "identity.whoami", new { }, "samplek_bbbbbbbbbbbbbbbb_the-secret");
        Assert.Equal("Integration:bbbbbbbbbbbbbbbb:", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("holder")}");
    }
}
