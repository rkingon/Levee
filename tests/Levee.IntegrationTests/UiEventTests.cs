using System.Net.Http.Json;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>The page and element a web says a call came from, kept on its event: written by the app's role, read by the drain's.</summary>
public sealed class UiEventTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ProductEventUi Page = new("/notes/{id}", "save", "note[text]", "Acme.Site");

    private static void Compose(IHostApplicationBuilder builder, string connection, Action<EventsOptions>? drains = null)
    {
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            if (drains is not null)
            {
                o.Events(drains);
            }
        });
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
    }

    /// <summary>A process that only drains, never started: each run is the test's to make.</summary>
    private static IHost Drainer(string connection, string drainConnection, string jobs, string name, EventsFrom from, IEventDrain drain)
    {
        var builder = Host.CreateApplicationBuilder();
        Compose(builder, connection, e => e.Drain(name, from, _ => drain, d => d.ConnectionString = drainConnection));
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs)).AddLeveeJobs();
        return builder.Build();
    }

    private static Task<int?> RunAsync(IHost host, string drain) => host.Services.GetRequiredService<DrainEventsWorker>().RunAsync(drain, Ct);

    [Fact]
    public async Task A_call_a_page_sent_keeps_its_page_on_its_committed_and_observed_events_and_one_no_page_sent_has_none()
    {
        var (drain, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var drainer = Drainer(postgres.App, postgres.Drain, postgres.Jobs, name, EventsFrom.Now, drain);
        await RunAsync(drainer, name);
        // The web-facing process, as the app's role: what it observes is read from its own buffer.
        var observed = new ObservedBuffer("web", 100);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        Compose(builder, postgres.App);
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton(new ObservedEvents([observed], null));
        await using var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() is ['B', 'e', 'a', 'r', 'e', 'r', ' ', .. var tenant]
            ? new Member($"ada@{tenant}", tenant)
            : null);
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        var tenant = $"t{Guid.CreateVersion7():N}";
        http.DefaultRequestHeaders.Authorization = new("Bearer", tenant);
        async Task Send(string operation, object input, ProductEventUi? ui)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/ops/{operation}", UriKind.Relative)) { Content = JsonContent.Create(input) };
            if (ui is not null)
            {
                request.Headers.Add(UiFacts.Header, UiFacts.Write(ui));
            }
            using var answered = await http.SendAsync(request, Ct);
            Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync(Ct));
        }

        await Send("notes.create", new { id = Guid.CreateVersion7(), tenant, text = "from the page" }, Page);
        await Send("notes.create", new { id = Guid.CreateVersion7(), tenant, text = "from no page" }, null);
        await Send("notes.list", new { tenant }, Page);
        await RunAsync(drainer, name);

        var committed = drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").ToList();
        Assert.Equal(2, committed.Count);
        Assert.All(committed, e => Assert.Equal(("committed", "http"), (e.Source, e.Entry)));
        // Its own member on the record, so the request's route and status are the platform's, beside the page's.
        var paged = Assert.Single(committed, e => e.Ui is not null);
        Assert.Equal(Page, paged.Ui);
        Assert.Equal(new ProductEventHttp("/ops/{name}", "POST", 200), paged.Http);
        // What its handler tracked commits with it, and came from the same page.
        Assert.Equal(Page, Assert.Single(drain.Events, e => e.Kind == "custom" && e.EventId.StartsWith(paged.EventId, StringComparison.Ordinal)).Ui);
        Assert.True(observed.Reader.TryRead(out var read));
        Assert.Equal(("observed", "notes.list", Page), (read.Source, read.Operation, read.Ui));
        Assert.Equal(1L, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and ui is null", tenant));
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task A_call_its_caller_says_an_assistant_sent_keeps_that_on_its_audit_and_its_event_and_one_that_says_nothing_has_none()
    {
        var (drain, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var drainer = Drainer(postgres.App, postgres.Drain, postgres.Jobs, name, EventsFrom.Now, drain);
        await RunAsync(drainer, name);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        Compose(builder, postgres.App);
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        await using var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() is ['B', 'e', 'a', 'r', 'e', 'r', ' ', .. var tenant]
            ? new Member($"ada@{tenant}", tenant)
            : null);
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        var tenant = $"o{Guid.CreateVersion7():N}";
        http.DefaultRequestHeaders.Authorization = new("Bearer", tenant);
        async Task Send(string text, string? origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/ops/notes.create", UriKind.Relative))
            {
                Content = JsonContent.Create(new { id = Guid.CreateVersion7(), tenant, text }),
            };
            if (origin is not null)
            {
                request.Headers.Add("Levee-Origin", origin);
            }
            using var answered = await http.SendAsync(request, Ct);
            Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync(Ct));
        }

        await Send("from the assistant", "assistant");
        await Send("from a page", null);
        await RunAsync(drainer, name);

        var committed = drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").ToList();
        Assert.Equal(["assistant", null], committed.OrderBy(e => e.At).Select(e => e.Http?.Origin));
        Assert.All(committed, e => Assert.Equal(("http", $"ada@{tenant}"), (e.Entry, e.Subject)));
        Assert.Equal(1L, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and entry = 'http' and http->>'origin' = 'assistant'", tenant));
        await app.StopAsync(Ct);
    }

    /// <summary>
    /// An installation from alpha.5, as its own <c>dotnet levee db schema</c>, <c>grants</c> and <c>drain</c> made it: written
    /// to and drained by this release before its owner upgrades it, and after, as the changelog says (<c>LeveeSchema.Upgrade</c>,
    /// then the grants again), without a record rewritten.
    /// </summary>
    [Fact]
    public async Task An_installation_from_alpha5_keeps_auditing_and_draining_before_and_after_its_upgrade_and_no_record_is_rewritten()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        string As(string role) => new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = role }.ConnectionString;
        async Task Run(string connection, string sql)
        {
            await using var open = new NpgsqlConnection(connection);
            await open.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, open);
            await command.ExecuteNonQueryAsync(Ct);
        }
        async Task<string> Text(string sql)
        {
            await using var open = new NpgsqlConnection(owner);
            await open.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, open);
            return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        }
        var alpha5 = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.5");
        await Run(owner, """
            create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole;
            create role drain login password 'drain' nosuperuser nobypassrls nocreatedb nocreaterole;
            create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole;
            revoke create on schema public from public;
            """);
        foreach (var file in new[] { "schema.sql", "grants.sql", "drain.sql" })
        {
            await Run(owner, await File.ReadAllTextAsync(Path.Combine(alpha5, file), Ct));
        }
        var tenant = $"t{Guid.CreateVersion7():N}";
        // As this release's unit of work writes, to the writer the installation has: the app's role, in its scope.
        Task Write(string operation, ProductEventUi? ui) => Run(As("app"), $"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'ada@{tenant}', '{operation}', '{"{}"}'::jsonb, '[]'::jsonb,
              '{new AuditEntry(DateTimeOffset.UtcNow, tenant, $"ada@{tenant}", operation, "{}") { Entry = Entry.Http, Http = new HttpArrival("/ops/{name}", "POST") { Ui = ui } }.Facts()}'::jsonb);
            commit;
            """);
        var (drain, name) = (new RecordingDrain(), "warehouse");
        using var drainer = Drainer(As("app"), As("drain"), owner, name, EventsFrom.Beginning, drain);

        // Not yet upgraded: the page is sent and not kept, and the drain reads what the audit has.
        await Write("probe.before", Page);
        await RunAsync(drainer, name);
        var stored = await Text("select pg_relation_filenode('public.levee_audit')::text");

        await Run(owner, PostgresFixture.Upgraded() + LeveeSchema.Grants("app") + LeveeSchema.DrainGrants("drain"));

        Assert.Equal(stored, await Text("select pg_relation_filenode('public.levee_audit')::text"));
        await Write("probe.after", Page);
        await Write("probe.no_page", null);
        await RunAsync(drainer, name);

        Assert.Equal(["probe.before", "probe.after", "probe.no_page"], drain.Events.Select(e => e.Operation));
        Assert.Equal([null, Page, null], drain.Events.Select(e => e.Ui));
        Assert.All(drain.Events, e => Assert.Equal(new ProductEventHttp("/ops/{name}", "POST", 200), e.Http));
    }
}
