using System.Net;
using System.Text;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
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
            await AsOwner(LeveeSchema.Upgrade());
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
            await AsOwner(LeveeSchema.Upgrade());
            await AsOwner(LeveeSchema.Upgrade());
            await AsOwner(PostgresFixture.ModulesAlone);
            var upgraded = await StartAsync();
            await AsOwner(PostgresFixture.Grants);

            Assert.Contains("public's inbox is from before 0.0.1-alpha.6.9", before, StringComparison.Ordinal);
            Assert.Equal("", upgraded);
            Assert.Equal("inbox_unrelated,levee_inbound_binding,levee_inbound_handed,levee_inbound_partition", await AsOwner(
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
}
