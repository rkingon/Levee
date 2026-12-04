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
/// An installation from alpha.6.6, brought up to date as the changelog says (<c>LeveeSchema.Upgrade</c>, then the grants): a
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
        await AsOwner(SampleDbContext.Sql);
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
}
