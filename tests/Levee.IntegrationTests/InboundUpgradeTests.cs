using System.Net;
using System.Text;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// An installation from before, brought up to date as the changelog says (<c>LeveeSchema.Upgrade</c>, then the grants): a
/// Host with an inbound source starts only once it's upgraded, and then keeps and processes what it's sent.
/// </summary>
public sealed class InboundUpgradeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_host_with_an_inbound_source_starts_only_once_the_installation_is_upgraded_and_granted()
    {
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(Ct);
        var owner = tls.Verified(container.GetConnectionString());
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.6.6");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await AsOwner(SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(owner) { Username = "jobs", Password = "jobs" }.ConnectionString;
        var keys = Directory.CreateTempSubdirectory("levee-inbound-upgrade-keys");
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-inbound-upgrade-tests");
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs().AddArgsEncryption(_ => { });
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new Member($"{connection}@acme", "acme"), InboundBinding.InScope(connection, "acme"),
                    new InboundMaterial(key))));
            var web = builder.Build();
            web.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
            return web;
        }
        async Task<string> StartAsync()
        {
            await using var web = Build();
            var refused = await Record.ExceptionAsync(() => web.StartAsync(Ct));
            if (refused is null)
            {
                await web.StopAsync(Ct);
            }
            return refused?.Message ?? "";
        }

        try
        {
            var before = await StartAsync();
            // The upgrade grants the inbox's functions to the runtime role it already names; the grants run again after, as ever.
            await AsOwner(PostgresFixture.SchemaUpgrade);
            await AsOwner(PostgresFixture.ModulesAlone);
            var upgraded = await StartAsync();
            await AsOwner(PostgresFixture.Grants);

            Assert.Contains("The inbound sources notes keep what they accept in Levee's inbox, and public's Levee schema has no levee_inbound", before, StringComparison.Ordinal);
            Assert.Equal("", upgraded);
            await using var web = Build();
            await web.StartAsync(Ct);
            using var http = web.GetTestClient();
            var id = Guid.CreateVersion7();
            var body = System.Text.Json.JsonSerializer.Serialize(new InboundNote(id.ToString(), "acme", "after the upgrade"), System.Text.Json.JsonSerializerOptions.Web);
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"evt_upgraded.{timestamp}."), Encoding.UTF8.GetBytes(body)));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/notes/c1")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                Headers = { { "webhook-id", "evt_upgraded" }, { "webhook-timestamp", timestamp }, { "webhook-signature", $"v1,{signature}" } },
            };
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(request, Ct)).StatusCode);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var state = "";
            while (state != "processed" && DateTime.UtcNow < deadline)
            {
                await using var connection = new NpgsqlConnection(owner);
                await connection.OpenAsync(Ct);
                await using var read = new NpgsqlCommand("select coalesce(max(state), '') from levee_inbound where event_key = 'evt_upgraded'", connection);
                state = (string)(await read.ExecuteScalarAsync(Ct))!;
                await Task.Delay(100, Ct);
            }
            Assert.Equal("processed", state);
            await web.StopAsync(Ct);
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }
    [Fact]
    public async Task An_alpha_6_8_inbox_admits_a_platforms_delivery_once_upgraded_and_keeps_what_it_had()
    {
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(Ct);
        var owner = tls.Verified(container.GetConnectionString());
        async Task<string> AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.6.8");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await AsOwner(SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        // The old check under the new one's own name, one of the app's beside it, and a delivery kept before.
        await AsOwner("""
            alter table levee_inbound rename constraint levee_inbound_check to levee_inbound_binding;
            alter table levee_inbound add constraint inbox_unrelated check (bound_scope <> bound_parent);
            insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, state, max_attempts)
              values (gen_random_uuid(), 'old', 'ns', 'vendor', 'k-old', 'c1', 'connection/c1', 't1', 'processed', 3);
            """);
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(owner) { Username = "jobs", Password = "jobs" }.ConnectionString;
        var keys = Directory.CreateTempSubdirectory("levee-inbound-upgrade-platform-keys");
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-inbound-upgrade-platform-tests");
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs().AddArgsEncryption(_ => { });
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeInbound<CatalogSource, CatalogChange>("catalog", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new SystemPrincipal(connection), InboundBinding.Platform(connection), new InboundMaterial(key))));
            var web = builder.Build();
            web.MapLeveeWebhook<CatalogSource>("/webhooks/catalog/{connection}");
            return web;
        }
        async Task<string> StartAsync()
        {
            await using var web = Build();
            var refused = await Record.ExceptionAsync(() => web.StartAsync(Ct));
            if (refused is null)
            {
                await web.StopAsync(Ct);
            }
            return refused?.Message ?? "";
        }

        try
        {
            var before = await StartAsync();
            await AsOwner(PostgresFixture.SchemaUpgrade);
            await AsOwner(PostgresFixture.SchemaUpgrade);
            await AsOwner(PostgresFixture.ModulesAlone);
            var upgraded = await StartAsync();
            await AsOwner(PostgresFixture.Grants);

            Assert.Contains("public's inbox is from before 0.0.1-alpha.6.9", before, StringComparison.Ordinal);
            Assert.Equal("", upgraded);
            Assert.Equal("inbox_unrelated,levee_inbound_binding,levee_inbound_handed,levee_inbound_holder,levee_inbound_partition", await AsOwner(
                "select string_agg(conname, ',' order by conname) from pg_constraint where conrelid = 'levee_inbound'::regclass and contype = 'c' and pg_get_constraintdef(oid) like '%bound_%'"));
            Assert.Equal("1", await AsOwner("select count(*)::text from levee_inbound where event_key = 'k-old'"));
            Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => AsOwner(
                "insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent, max_attempts) values (gen_random_uuid(), 'old', 'ns', 'vendor', 'k-both', 'c1', 's', 't1', 'o1', 3)"))).SqlState);
            await using var web = Build();
            await web.StartAsync(Ct);
            using var http = web.GetTestClient();
            var body = System.Text.Json.JsonSerializer.Serialize(new CatalogChange(Guid.CreateVersion7().ToString(), "gold", "noop"), System.Text.Json.JsonSerializerOptions.Web);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery("/webhooks/catalog/cms", key, body, "evt_platform"), Ct)).StatusCode);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var state = "";
            while (state != "processed" && DateTime.UtcNow < deadline)
            {
                state = await AsOwner("select coalesce(max(state), '') from levee_inbound where event_key = 'evt_platform'");
                await Task.Delay(100, Ct);
            }
            Assert.Equal("processed", state);
            await web.StopAsync(Ct);
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    /// <summary>A server serving verified TLS with the app's and the jobs' roles, an installation of 0.16.0's in a database of its own.</summary>
    private sealed class Installed : IAsyncDisposable
    {
        private readonly PostgresTls _tls;
        private readonly Testcontainers.PostgreSql.PostgreSqlContainer _container;

        private Installed(PostgresTls tls, Testcontainers.PostgreSql.PostgreSqlContainer container, string owner)
        {
            _tls = tls;
            _container = container;
            Owner = owner;
        }

        public string Owner { get; }

        public string App => new NpgsqlConnectionStringBuilder(Owner) { Username = "app", Password = "app" }.ConnectionString;

        public string Jobs => new NpgsqlConnectionStringBuilder(Owner) { Username = "jobs", Password = "jobs" }.ConnectionString;

        /// <summary>0.14.0's DDL, which is 0.16.0's for the inbox: its SQL unchanged since 0.12.0.</summary>
        public static async Task<Installed> StartAsync()
        {
            var tls = PostgresTls.Make();
            var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
            await container.StartAsync(Ct);
            var installed = new Installed(tls, container, tls.Verified(container.GetConnectionString()));
            var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
            await installed.OwnerAsync("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
            await installed.OwnerAsync(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
            await installed.OwnerAsync(SampleDbContext.Sql + PostgresFixture.SampleHeld);
            await installed.OwnerAsync(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
            return installed;
        }

        public async Task<string> OwnerAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(Owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        }

        /// <summary>As the app's role, in a transaction of Levee's own bookkeeping of deliveries, as the platform, as the inbox's callers are.</summary>
        public async Task<string> InboxAsync(string sql, params object[] parameters)
        {
            await using var connection = new NpgsqlConnection(App);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var own = new NpgsqlCommand($"select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true), set_config('levee.platform', 'on', true)", connection, transaction))
            {
                await own.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = parameter });
            }
            var result = (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
            await transaction.CommitAsync(Ct);
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            await _container.DisposeAsync();
            _tls.Dispose();
        }
    }

    /// <summary>What the owner's deploy runs from 0.17.0: core's upgrade, the modules the app composes, then the grants.</summary>
    private static string Deployed() => $"{PostgresFixture.SchemaUpgrade}\n{PostgresFixture.Modules}\n{PostgresFixture.Grants}";

    /// <summary>
    /// 0.17.0 moves a vendor's deliveries into the inbound module. A 0.16.0 inbox with a delivery in the middle of its processing
    /// (its first attempt running, a step decided, then its worker gone), a poll's cursor and a socket's claim keeps every row
    /// through the owner's deploy; until the module step, a Host composing it doesn't start. After, the delivery's next attempt
    /// reads back what the first decided and writes once, the first attempt fenced; the poll resumes at its cursor, and the
    /// socket's next holder takes over its claim and its cursor.
    /// </summary>
    [Fact]
    public async Task A_0_16_inbox_carries_on_through_the_owners_module_step_its_delivery_mid_processing_finished_once()
    {
        await using var installed = await Installed.StartAsync();
        var keys = Directory.CreateTempSubdirectory("levee-inbound-module-keys");
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(installed.App));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-inbound-module-tests");
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(installed.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs().AddArgsEncryption(_ => { });
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeInbound<CountedNotes, InboundNote>("counted", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new Member($"{connection}@acme", "acme"), InboundBinding.InScope(connection, "acme"),
                    new InboundMaterial(key))));
            var web = builder.Build();
            web.MapLeveeWebhook<CountedNotes>("/webhooks/counted/{connection}");
            return web;
        }

        try
        {
            // As 0.16.0's Host kept it: its payload and its decision sealed by the ring every node shares, which 0.17.0's opens.
            var note = Guid.CreateVersion7();
            var claim = Guid.CreateVersion7();
            var receipt = Guid.CreateVersion7();
            string payload, decided;
            await using (var sealing = Build())
            {
                var seal = sealing.Services.GetRequiredService<IInboundQueue>().Seal!;
                payload = InboxEntry.Payload(seal, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new InboundNote(note.ToString(), "acme", "carried"), System.Text.Json.JsonSerializerOptions.Web));
                decided = seal.Seal(Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(41, LeveeJson.Options)));
            }
            await installed.InboxAsync(
                "select public.levee_inbound_accept('public.oxbow_job'::regclass, $1, 'counted', 'c1', 'vendor', 'evt_mid', 'c1', 'c1@acme', 'acme', null, null, $2, 'default', 5)::text",
                receipt, payload);
            var job = await installed.OwnerAsync($"select job_id::text from levee_inbound where id = '{receipt}'");
            var first = await installed.OwnerAsync($"""
                update oxbow_job set state = 'running', attempt = attempt + 1, attempted_at = clock_timestamp() - interval '1 hour' where id = {job}
                returning to_char(attempted_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
                """);
            var attempted = DateTimeOffset.Parse(first, System.Globalization.CultureInfo.InvariantCulture);
            await installed.InboxAsync("select public.levee_inbound_load('public.oxbow_job'::regclass, $1, $2)::text", long.Parse(job, System.Globalization.CultureInfo.InvariantCulture), attempted);
            await installed.InboxAsync("select public.levee_inbound_decide($1, 'count', $2)", receipt, decided);
            await installed.OwnerAsync($"""
                insert into levee_inbound_cursor (source, namespace, connection, cursor) values ('polls', 'p1', 'c9', 'page-7');
                insert into levee_inbound_socket (source, namespace, connection, claim, claimed_until, taken_at, held_until, cursor)
                  values ('sockets', 's1', 'c8', '{claim}', clock_timestamp() - interval '1 minute', clock_timestamp() - interval '1 hour', clock_timestamp() + interval '1 hour', 'seq-7');
                """);
            const string Kept = "select (select count(*) from levee_inbound)::text || '|' || (select count(*) from levee_inbound_decision)::text || '|' "
                + "|| (select count(*) from levee_inbound_cursor)::text || '|' || (select count(*) from levee_inbound_socket)::text";
            var before = await installed.OwnerAsync(Kept);

            await installed.OwnerAsync(PostgresFixture.SchemaUpgrade);
            await installed.OwnerAsync(PostgresFixture.Grants);
            var unmoduled = await Record.ExceptionAsync(async () =>
            {
                await using var web = Build();
                await web.StartAsync(Ct);
                await web.StopAsync(Ct);
            });
            await installed.OwnerAsync(Deployed());

            Assert.Contains("The app composes Levee's module inbound, and public's schema doesn't hold it", unmoduled?.Message, StringComparison.Ordinal);
            Assert.Equal(before, await installed.OwnerAsync(Kept));
            Assert.Equal($"{InboundSchema.Version}", await installed.OwnerAsync("select version::text from levee_module where name = 'inbound'"));
            Assert.Contains("page-7", await installed.InboxAsync("select public.levee_inbound_poll_claim('polls', 'p1', '', 'c9', interval '2 minutes')::text"), StringComparison.Ordinal);
            Assert.Contains("seq-7", await installed.InboxAsync(
                $"select public.levee_inbound_socket_take('sockets', 's1', 'c8', '{claim}'::uuid, interval '1 minute', interval '1 hour')::text"), StringComparison.Ordinal);

            // Its worker gone, the job is taken again, as Oxbow's rescue hands it back.
            await installed.OwnerAsync($"update oxbow_job set state = 'retryable', scheduled_at = clock_timestamp() where id = {job}");
            await using (var web = Build())
            {
                await web.StartAsync(Ct);
                var deadline = DateTime.UtcNow.AddSeconds(30);
                var state = "";
                while (state != "processed" && DateTime.UtcNow < deadline)
                {
                    state = await installed.OwnerAsync($"select state from levee_inbound where id = '{receipt}'");
                    await Task.Delay(100, Ct);
                }
                await web.StopAsync(Ct);
                Assert.Equal("processed", state);
            }

            Assert.Equal("2", await installed.OwnerAsync($"select attempts::text from levee_inbound where id = '{receipt}'"));
            Assert.Equal("carried, after 41", await installed.OwnerAsync($"select text from notes where id = '{note}'"));
            Assert.Equal(1, CountedNotes.Ran[note]);
            Assert.Equal(OxbowSql.Superseded, (await Assert.ThrowsAsync<PostgresException>(() => installed.InboxAsync(
                "select public.levee_inbound_settle('public.oxbow_job'::regclass, $1, $2, 'processed', null, null)::text",
                long.Parse(job, System.Globalization.CultureInfo.InvariantCulture), attempted))).SqlState);
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The inbound module's first schema, installed as its owner's deploy installed it, with a delivery waiting: the deploy that
    /// installs its second keeps every row, bound to no holder, so the delivery is processed as it would have been; the accept a
    /// Host from before calls through a rolling deploy is still there and granted beside the one that binds a holder.
    /// </summary>
    [Fact]
    public async Task The_modules_first_schema_upgrades_to_holders_with_its_waiting_delivery_kept_and_processed_unheld()
    {
        await using var installed = await Installed.StartAsync();
        await installed.OwnerAsync(PostgresFixture.SchemaUpgrade);
        await installed.OwnerAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "inbound-1", "module.sql"), Ct));
        await installed.OwnerAsync(PostgresFixture.Grants);
        var keys = Directory.CreateTempSubdirectory("levee-inbound-held-upgrade-keys");
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(installed.App));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-inbound-held-upgrade-tests");
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(installed.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs().AddArgsEncryption(_ => { });
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new Member($"{connection}@acme", "acme"), InboundBinding.InScope(connection, "acme"),
                    new InboundMaterial(key))));
            var web = builder.Build();
            web.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
            return web;
        }

        try
        {
            var note = Guid.CreateVersion7();
            string payload;
            await using (var sealing = Build())
            {
                payload = InboxEntry.Payload(sealing.Services.GetRequiredService<IInboundQueue>().Seal!,
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new InboundNote(note.ToString(), "acme", "waited"), System.Text.Json.JsonSerializerOptions.Web));
            }
            await installed.InboxAsync(
                "select public.levee_inbound_accept('public.oxbow_job'::regclass, gen_random_uuid(), 'notes', 'n1', 'vendor', 'evt_waiting', 'n1', 'n1@acme', 'acme', null, null, $1, 'default', 5)::text",
                payload);
            Assert.Equal("1", await installed.OwnerAsync("select version::text from levee_module where name = 'inbound'"));

            await installed.OwnerAsync(Deployed());

            Assert.Equal($"{InboundSchema.Version}", await installed.OwnerAsync("select version::text from levee_module where name = 'inbound'"));
            Assert.Equal("1|0", await installed.OwnerAsync(
                "select count(*)::text || '|' || count(bound_holder)::text from levee_inbound where event_key = 'evt_waiting'"));
            foreach (var accept in new[] { "integer", "integer, text" })
            {
                Assert.Equal("true", await installed.OwnerAsync(
                    $"select has_function_privilege('app', 'public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, {accept})', 'execute')::text"));
            }
            await using (var web = Build())
            {
                await web.StartAsync(Ct);
                var deadline = DateTime.UtcNow.AddSeconds(30);
                var state = "";
                while (state != "processed" && DateTime.UtcNow < deadline)
                {
                    state = await installed.OwnerAsync("select state from levee_inbound where event_key = 'evt_waiting'");
                    await Task.Delay(100, Ct);
                }
                await web.StopAsync(Ct);
                Assert.Equal("processed", state);
            }
            Assert.Equal("waited", await installed.OwnerAsync($"select text from notes where id = '{note}'"));
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The module's third schema, as 0.21.0 installed it, its cursors bound to nothing: the deploy that installs its fourth keeps them, and
    /// the claim that binds one to its root adopts it for a root with no grant and reads it from nothing under a grant, since
    /// no one can say whether its consent changed meanwhile. The claim a Host from before calls is still granted beside it.
    /// </summary>
    [Fact]
    public async Task The_modules_third_schemas_cursors_are_adopted_without_a_grant_and_read_from_nothing_under_one()
    {
        await using var installed = await Installed.StartAsync();
        await installed.OwnerAsync(PostgresFixture.SchemaUpgrade);
        await installed.OwnerAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.21.0", "modules.sql"), Ct));
        await installed.OwnerAsync(PostgresFixture.Grants);
        Assert.Equal("3", await installed.OwnerAsync("select version::text from levee_module where name = 'inbound'"));
        await installed.OwnerAsync("""
            insert into levee_inbound_cursor (source, namespace, connection, cursor) values
              ('polls', 'plain', 'c1', 'page-7'), ('polls', 'granted', 'c2', 'page-9')
            """);

        await installed.OwnerAsync(Deployed());

        Assert.Equal($"{InboundSchema.Version}", await installed.OwnerAsync("select version::text from levee_module where name = 'inbound'"));
        Assert.Equal("2|0", await installed.OwnerAsync("select count(*)::text || '|' || count(bound)::text from levee_inbound_cursor"));
        Assert.Contains("page-7", await installed.InboxAsync("select public.levee_inbound_poll_claim('polls', 'plain', '', 'c1', interval '2 minutes', null)::text"),
            StringComparison.Ordinal);
        Assert.Contains("\"cursor\": null", await installed.InboxAsync(
            "select public.levee_inbound_poll_claim('polls', 'granted', '', 'c2', interval '2 minutes', 'public.mail_lines/c2/g2')::text"), StringComparison.Ordinal);
        Assert.Equal("true", await installed.OwnerAsync(
            "select has_function_privilege('app', 'public.levee_inbound_poll_claim(text, text, text, text, interval)', 'execute')::text"));
    }

    /// <summary>
    /// An installation that kept a vendor's deliveries before 0.17.0 and composes no inbound module now: its rows stay, as Levee
    /// drops nothing, and the grants no longer give the app's role the inbox's functions.
    /// </summary>
    [Fact]
    public async Task A_0_16_inbox_whose_app_composes_no_inbound_module_keeps_its_rows_and_its_functions_go_ungranted()
    {
        await using var installed = await Installed.StartAsync();
        await installed.InboxAsync(
            "select public.levee_inbound_accept('public.oxbow_job'::regclass, gen_random_uuid(), 'old', 'c1', 'vendor', 'evt_old', 'c1', 'c1@acme', 'acme', null, null, 'sealed', 'default', 5)::text");
        // As 0.16.0 granted it: the accept that binds no holder.
        const string accept = "public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer)";
        Assert.Equal("true", await installed.OwnerAsync($"select has_function_privilege('app', '{accept}', 'execute')::text"));

        await installed.OwnerAsync($"{PostgresFixture.SchemaUpgrade}\n{LeveeSchema.Grants("app", "public", OxbowSql.Grants("app", "jobs"))}");

        Assert.Equal("1", await installed.OwnerAsync("select count(*)::text from levee_inbound where event_key = 'evt_old'"));
        Assert.Equal("false", await installed.OwnerAsync($"select has_function_privilege('app', '{accept}', 'execute')::text"));
    }

    /// <summary>
    /// A delivery whose write committed before the owner's module step, as a Host still running 0.16.0 through the deploy
    /// commits one, its attempt failing after: retried once the module has taken over the inbox, it's answered what the write
    /// committed, writing nothing twice.
    /// </summary>
    [Fact]
    public async Task A_deliverys_write_committed_before_the_module_step_isnt_written_again_by_its_retry()
    {
        await using var installed = await Installed.StartAsync();
        var keys = Directory.CreateTempSubdirectory("levee-inbound-module-keys");
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        WebApplication Build(IRetryPolicy retries)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(installed.App));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-inbound-module-tests");
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(installed.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs().AddArgsEncryption(_ => { });
            builder.Services.AddSingleton(retries);
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new Member($"{connection}@acme", "acme"), InboundBinding.InScope(connection, "acme"),
                    new InboundMaterial(key))));
            var web = builder.Build();
            web.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
            return web;
        }
        async Task<string> UntilAsync(string sql, string expected)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var found = "";
            while (found != expected && DateTime.UtcNow < deadline)
            {
                found = await installed.OwnerAsync(sql);
                await Task.Delay(100, Ct);
            }
            return found;
        }

        try
        {
            var note = Guid.CreateVersion7();
            await installed.OwnerAsync(Deployed());
            await using (var web = Build(new RetryLater()))
            {
                await web.StartAsync(Ct);
                using var http = web.GetTestClient();
                var body = System.Text.Json.JsonSerializer.Serialize(new InboundNote(note.ToString(), "acme", "kept", Fail: "after-write"), System.Text.Json.JsonSerializerOptions.Web);
                Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery("/webhooks/notes/c1", key, body, "evt_written"), Ct)).StatusCode);
                Assert.Equal("1|retryable", await UntilAsync(
                    $"select (select count(*) from notes where id = '{note}')::text || '|' || (select j.state::text from oxbow_job j join levee_inbound i on i.job_id = j.id where i.event_key = 'evt_written')",
                    "1|retryable"));
                await web.StopAsync(Ct);
            }
            // As an installation from before 0.17.0 holds the inbox: its tables and rows, and no module recorded.
            await installed.OwnerAsync("delete from levee_module_function where module = 'inbound'; delete from levee_module where name = 'inbound';");

            await installed.OwnerAsync(Deployed());
            await installed.OwnerAsync("update oxbow_job j set scheduled_at = clock_timestamp() from levee_inbound i where i.job_id = j.id and i.event_key = 'evt_written'");
            await using (var web = Build(new RetrySoon()))
            {
                await web.StartAsync(Ct);
                Assert.Equal("processed", await UntilAsync("select state from levee_inbound where event_key = 'evt_written'", "processed"));
                await web.StopAsync(Ct);
            }

            Assert.Equal("1|2", await installed.OwnerAsync($"select (select count(*) from notes where id = '{note}')::text || '|' || (select attempts::text from levee_inbound where event_key = 'evt_written')"));
            Assert.Equal(2, NoteSource.Ran[note]);
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A connection's poll and a socket's holder queued by 0.16.0's inbox before the owner's deploy keep their kinds and their
    /// arguments, so the module's workers run them once it's installed: each a connection gone since, ended as such.
    /// </summary>
    [Fact]
    public async Task A_poll_and_a_socket_holder_queued_before_the_module_step_are_run_by_the_modules_workers()
    {
        await using var installed = await Installed.StartAsync();
        var (polled, held) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var poll = await installed.OwnerAsync($$"""
            insert into oxbow_job (kind, args, queue, max_attempts)
              values ('{{InboundSchema.InboundPollJobKind}}', '{"source": "note-polls", "connection": "{{polled}}", "namespace": "notes/{{polled}}@scope:acme"}', 'default', 1)
            returning id::text
            """);
        var hold = await installed.OwnerAsync($$"""
            insert into oxbow_job (kind, args, queue, max_attempts)
              values ('{{InboundSchema.InboundSocketJobKind}}', '{"source": "note-sockets", "connection": "{{held}}", "over": null}', 'holders', 1)
            returning id::text
            """);

        await installed.OwnerAsync(Deployed());
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(installed.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection().SetApplicationName("levee-inbound-module-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(installed.Jobs), o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            o.Queues["holders"] = new QueueOptions { MaxWorkers = 1 };
        }).AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeInbound<NotePolls, InboundNote>("note-polls", o =>
        {
            o.PollFrom<Sample.Domain.Note>();
            o.PolledBy<NotePolls>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<NoteSockets, InboundNote>("note-sockets", o =>
        {
            o.HoldFrom<Sample.Domain.Note>();
            o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "holders");
        });
        // Bound so the Host starts; no holder reaches it, its connection gone.
        builder.Services.AddScoped<IProjectSocket>(_ => throw new InvalidOperationException("A holder of a connection that's gone opens nothing."));
        await using var web = builder.Build();
        await web.StartAsync(Ct);
        var states = "";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (states != "completed|completed" && DateTime.UtcNow < deadline)
        {
            states = await installed.OwnerAsync($"select (select state::text from oxbow_job where id = {poll}) || '|' || (select state::text from oxbow_job where id = {hold})");
            await Task.Delay(100, Ct);
        }
        await web.StopAsync(Ct);

        Assert.Equal("completed|completed", states);
    }

    /// <summary>A failed attempt retried an hour later: past the test, so its Host stops before the retry.</summary>
    private sealed class RetryLater : IRetryPolicy
    {
        public DateTimeOffset NextRetry(JobRow job) => DateTimeOffset.UtcNow.AddHours(1);
    }
}

/// <summary>A note written once, its text saying what the delivery decided it had counted.</summary>
internal sealed class CountedNotes : IInboundSource<InboundNote>
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Ran = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(InboundNote note, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var counted = await send.DecideAsync("count", new CountNotes(note.Tenant), null, ct);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }
        var id = Guid.Parse(note.Id);
        Ran.AddOrUpdate(id, 1, (_, n) => n + 1);
        var created = await send.WriteAsync("note", new CreateNote(id, note.Tenant, $"{note.Text}, after {counted.Value}"), ct);
        return created.IsSuccess ? Unit.Value : created.Error;
    }
}

/// <summary>A note's connection polled: the poll of one that's gone never reaches it.</summary>
internal sealed class NotePolls : IInboundHook<InboundNote>, IInboundPoll<InboundNote>
{
    public Task<Result<InboundPage<InboundNote>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        Task.FromResult(Result<InboundPage<InboundNote>>.Success(new InboundPage<InboundNote>([], poll.Cursor)));

    public Task<Result<Unit>> DeliverAsync(InboundNote record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A note's connection held open: the holder of one that's gone never reaches its socket.</summary>
internal sealed class NoteSockets : IInboundHook<InboundNote>
{
    public Task<Result<Unit>> DeliverAsync(InboundNote record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
