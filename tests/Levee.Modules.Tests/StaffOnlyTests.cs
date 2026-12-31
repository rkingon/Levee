using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Fixtures.Tally;
using Levee.Fixtures.Tally.Client;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Modules.Tests;

/// <summary>
/// A module's operations, end to end: in the catalog where the module is composed, handled by its package; the platform's
/// staff's alone unless the app opens one, its policy still deciding; listed to staff alone, over HTTP and MCP; sent by a client
/// that references the module's contracts and nothing of its package; and a destructive one run only once a person approved
/// that very call.
/// </summary>
public sealed class StaffOnlyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Staff Ada = new("ada");

    internal static Task<LeveePostgres> StartAsync() =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
            Jobs = true,
        }, Ct);

    internal static WebApplication Host(LeveePostgres postgres, Action<LeveeOptions>? configure = null, Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration, configure);
        builder.Services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<TallyDb>();
        builder.Services.AddSingleton<IAccessPolicy, StaffAccess>();
        // The queue's tables are installed, so the Host holds them: enqueue-only, as a Host that works no queue.
        builder.Services.AddLeveeOxbow(jobs: null).AddLeveeJobs();
        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapLeveeOperations(Caller);
        return app;
    }

    // Who a request is, as the test names it: staff:<subject> or member:<subject>@<tenant>.
    private static Principal? Caller(HttpContext http) => http.Request.Headers["X-Caller"].ToString().Split(':', 2) switch
    {
        ["staff", var subject] => new Staff(subject),
        ["member", var who] => new Member(who, who[(who.IndexOf('@', StringComparison.Ordinal) + 1)..]),
        _ => null,
    };

    internal static HttpClient As(WebApplication app, string caller)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add("X-Caller", caller);
        return http;
    }

    internal static async Task<Guid> NoteAsync(Dispatcher dispatcher, string tenant)
    {
        var id = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new NoteTally(id, tenant, "a line"), new Member($"ada@{tenant}", tenant), Ct)).IsSuccess);
        return id;
    }

    [Fact]
    public void The_modules_operations_are_in_the_catalog_where_it_is_composed_its_own_and_staff_only()
    {
        var count = LeveeComposition.Catalog.Find("levee.tally.count_in");
        var forget = LeveeComposition.Catalog.Find("levee.tally.forget");

        Assert.Equal(("tally", true, false), (count?.Module, count?.StaffOnly, count?.Destructive));
        Assert.Equal(("tally", true, true), (forget?.Module, forget?.StaffOnly, forget?.Destructive));
        // What a client or a web reads, from the contracts alone, says the same.
        Assert.Equal("tally", Levee.Fixtures.Tally.Contracts.LeveeCatalog.Catalog.Find("levee.tally.count_in")?.Module);
    }

    [Fact]
    public async Task Staff_run_it_and_the_apps_policy_still_vetoes()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"s-{Guid.NewGuid():N}";
        await NoteAsync(dispatcher, tenant);

        var counted = await dispatcher.SendAsync(new CountTallyIn(tenant), Ada, Ct);
        var vetoed = await dispatcher.SendAsync(new CountTallyIn(StaffAccess.Vetoed), Ada, Ct);

        Assert.Equal(1, counted.Value);
        Assert.Equal("access.vetoed", vetoed.Error?.Code);
    }

    [Fact]
    public async Task Anyone_but_staff_is_refused_before_the_policy_however_it_grants()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"n-{Guid.NewGuid():N}";
        // The policy grants each of these the tenant; only staff pass the gate.
        Principal[] callers =
        [
            new Member($"ada@{tenant}", tenant),
            new SystemPrincipal("levee.test"),
            new JobPrincipal("levee.test", System: true),
            new PlatformClient("back-office", new HashSet<string>(StringComparer.Ordinal) { "levee.tally.read" }),
            new SaysOperator("mallory"),
        ];

        foreach (var caller in callers)
        {
            var refused = await dispatcher.SendAsync(new CountTallyIn(tenant), caller, Ct);
            Assert.Equal((caller.GetType().Name, LeveeErrors.StaffOnly), (caller.GetType().Name, refused.Error?.Code));
        }
    }

    [Fact]
    public async Task A_client_staff_connected_passes_as_staff_held_to_its_words_and_only_while_bound_to_its_connection()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"d-{Guid.NewGuid():N}";
        await NoteAsync(dispatcher, tenant);
        StaffConnection Connected(params string[] words)
        {
            var connection = new StaffConnection("ada", "https://client.example/c.json", new HashSet<string>(words, StringComparer.Ordinal));
            StaffDelegation.Keep(connection, new StaffConsent("consent", Guid.NewGuid(), "https://app.test/mcp", connection.Client));
            return connection;
        }

        var counted = await dispatcher.SendAsync(new CountTallyIn(tenant), Connected("levee.tally.read"), Ct);
        var beyond = await dispatcher.SendAsync(new CountTallyIn(tenant), Connected("levee.tally.write"), Ct);
        var unbound = await dispatcher.SendAsync(new CountTallyIn(tenant),
            new StaffConnection("ada", "https://client.example/c.json", new HashSet<string>(StringComparer.Ordinal) { "levee.tally.read" }), Ct);

        Assert.Equal(1, counted.Value);
        Assert.Equal(LeveeErrors.AccessNotGranted, beyond.Error?.Code);
        Assert.Equal(LeveeErrors.StaffOnly, unbound.Error?.Code);
    }

    [Fact]
    public async Task Opened_beyond_staff_the_apps_policy_decides_others_as_its_own()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres, o => o.BeyondStaff<CountTallyIn>());
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"o-{Guid.NewGuid():N}";
        await NoteAsync(dispatcher, tenant);

        var own = await dispatcher.SendAsync(new CountTallyIn(tenant), new Member($"bob@{tenant}", tenant), Ct);
        var other = await dispatcher.SendAsync(new CountTallyIn(tenant), new Member("eve@elsewhere", "elsewhere"), Ct);

        Assert.Equal(1, own.Value);
        Assert.Equal("access.tenant", other.Error?.Code);
    }

    [Fact]
    public void Opening_what_isnt_a_modules_operation_refuses_the_start()
    {
        var services = new ServiceCollection();
        services.AddLeveeOperations(configure: o => o.BeyondStaff<NoteTally>());
        services.AddSingleton<IAccessPolicy, StaffAccess>();
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Dispatcher>());

        Assert.Contains("o.BeyondStaff<NoteTally>()", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_the_Host_registers_for_a_modules_operation_after_composing_refuses_the_start()
    {
        var services = new ServiceCollection();
        services.AddLeveeOperations();
        services.AddSingleton<IAccessPolicy, StaffAccess>();
        services.AddScoped<IOperationHandler<CountTallyIn, long>, CountTallyElsewhere>();
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Dispatcher>());

        Assert.Contains("levee.tally.count_in", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listed_over_HTTP_to_staff_alone_with_a_policy_that_answers_nothing_of_listing()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);

        async Task<List<string>> ListedAsync(string caller) =>
            [.. (await As(app, caller).GetFromJsonAsync<JsonElement>("/ops", Ct)).EnumerateArray().Select(o => o.GetProperty("name").GetString()!)];

        Assert.Contains("levee.tally.count_in", await ListedAsync("staff:ada"));
        Assert.DoesNotContain("levee.tally.count_in", await ListedAsync("member:bob@acme"));
        Assert.Contains("tally.note", await ListedAsync("member:bob@acme"));
    }

    [Fact]
    public async Task A_client_referencing_the_contracts_alone_sends_it_over_the_wire_held_as_any_call()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);
        var tenant = $"c-{Guid.NewGuid():N}";
        await NoteAsync(app.Services.GetRequiredService<Dispatcher>(), tenant);

        var staff = await TallyConsole.CountAsync(As(app, "staff:ada"), tenant, Ct);
        var member = await TallyConsole.CountAsync(As(app, $"member:bob@{tenant}"), tenant, Ct);

        Assert.Equal(1, staff.Value);
        Assert.Equal(LeveeErrors.StaffOnly, member.Error?.Code);
    }

    // A person's approval, as the app composes it: the call recorded for them by its receipt, spent in the approved call's own
    // transaction in the app's database.
    private sealed class TableApprovals(IAmbientTransaction ambient) : IApprovals
    {
        public static readonly System.Collections.Concurrent.ConcurrentQueue<ApprovalAsked> Pending = new();

        public async Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct)
        {
            var (connection, transaction) = ambient.Current!.Value;
            // Bound to the whole call: who sends it, which operation, where, and its input.
            await using var spend = new NpgsqlCommand("""
                delete from approvals.granted where hash = @hash and subject = @subject and operation = @operation and scope = @scope returning 1
                """, (NpgsqlConnection)connection, (NpgsqlTransaction)transaction);
            spend.Parameters.AddWithValue("hash", asked.Hash);
            spend.Parameters.AddWithValue("subject", asked.Principal.Subject);
            spend.Parameters.AddWithValue("operation", asked.Operation.Name);
            spend.Parameters.AddWithValue("scope", asked.Scope.Key ?? "");
            return await spend.ExecuteScalarAsync(ct) is not null ? ApprovalSpend.Spent : ApprovalSpend.Unapproved;
        }

        public bool Stands(ApprovalAsked asked) => true;

        public Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct)
        {
            Pending.Enqueue(asked);
            return Task.FromResult<ApprovalPending>(new ApprovalPending.Kept(asked.Hash));
        }
    }

    internal static async Task<LeveePostgres> WithApprovalsAsync()
    {
        var postgres = await StartAsync();
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        var app = new NpgsqlConnectionStringBuilder(postgres.App).Username;
        await using var make = new NpgsqlCommand($"""
            create schema if not exists approvals;
            create table if not exists approvals.granted (hash text not null, subject text not null, operation text not null, scope text not null);
            alter table approvals.granted enable row level security;
            alter table approvals.granted force row level security;
            create policy granted_to_whoever_asks on approvals.granted using (true);
            grant usage on schema approvals to "{app}";
            grant select, delete on approvals.granted to "{app}";
            """, owner);
        await make.ExecuteNonQueryAsync(Ct);
        return postgres;
    }

    // What the person does with a receipt: approves the very call it names, as it was recorded for them, once.
    internal static async Task ApproveAsync(LeveePostgres postgres, string receipt, string subject)
    {
        var asked = TableApprovals.Pending.Last(a => a.Hash == receipt && a.Principal.Subject == subject);
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var approve = new NpgsqlCommand("insert into approvals.granted (hash, subject, operation, scope) values (@hash, @subject, @operation, @scope)", owner);
        approve.Parameters.AddWithValue("hash", asked.Hash);
        approve.Parameters.AddWithValue("subject", asked.Principal.Subject);
        approve.Parameters.AddWithValue("operation", asked.Operation.Name);
        approve.Parameters.AddWithValue("scope", asked.Scope.Key ?? "");
        await approve.ExecuteNonQueryAsync(Ct);
    }

    private static string Receipt(Error? refused)
    {
        Assert.Equal(LeveeErrors.ApprovalRequired, refused?.Code);
        return System.Text.RegularExpressions.Regex.Match(refused!.Message, "receipt is ([0-9a-f]{64})").Groups[1].Value;
    }

    internal static WebApplication Approving(LeveePostgres postgres) =>
        Host(postgres, services: s => s.AddScoped<IApprovals, TableApprovals>());

    [Fact]
    public async Task A_destructive_call_with_no_approval_composed_is_refused_and_does_nothing()
    {
        await using var postgres = await StartAsync();
        await using var app = Host(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"a-{Guid.NewGuid():N}";
        var line = await NoteAsync(dispatcher, tenant);

        var refused = await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct);

        Assert.Equal(LeveeErrors.ApprovalRequired, refused.Error?.Code);
        Assert.Contains("Fix:", refused.Error!.Message, StringComparison.Ordinal);
        Assert.True(await KeptAsync(postgres, line));
    }

    [Fact]
    public async Task A_destructive_call_runs_once_a_person_approved_that_very_call_and_its_approval_is_spent_with_it()
    {
        await using var postgres = await WithApprovalsAsync();
        await using var app = Approving(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"p-{Guid.NewGuid():N}";
        var line = await NoteAsync(dispatcher, tenant);
        var other = await NoteAsync(dispatcher, tenant);

        var receipt = Receipt((await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct)).Error);
        await ApproveAsync(postgres, receipt, Ada.Subject);
        // Approved for one line, never another: the approval is of the whole input.
        var changed = await dispatcher.SendAsync(new ForgetTally(other, tenant), Ada, Ct);
        // Nor for another caller.
        var someoneElse = await dispatcher.SendAsync(new ForgetTally(line, tenant), new Staff("bob"), Ct);
        var approved = await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct);
        var again = await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct);

        Assert.Equal(LeveeErrors.ApprovalRequired, changed.Error?.Code);
        Assert.Equal(LeveeErrors.ApprovalRequired, someoneElse.Error?.Code);
        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal(LeveeErrors.ApprovalRequired, again.Error?.Code);
        Assert.Contains(TableApprovals.Pending, a => a.Hash == receipt && a.Operation.Name == "levee.tally.forget" && a.Principal == Ada);
    }

    [Fact]
    public async Task A_call_that_fails_after_its_approval_leaves_it_for_its_retry()
    {
        await using var postgres = await WithApprovalsAsync();
        await using var app = Approving(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"f-{Guid.NewGuid():N}";
        var line = Guid.CreateVersion7();
        await ApproveAsync(postgres, Receipt((await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct)).Error), Ada.Subject);

        var failed = await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct);
        Assert.True((await dispatcher.SendAsync(new NoteTally(line, tenant, "now it's there"), new Member($"ada@{tenant}", tenant), Ct)).IsSuccess);
        var retried = await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct);

        Assert.Equal(TallyErrors.Unknown, failed.Error?.Code);
        Assert.True(retried.IsSuccess, retried.Error?.Message);
    }

    [Fact]
    public async Task Two_calls_at_once_with_one_approval_and_no_key_run_once()
    {
        await using var postgres = await WithApprovalsAsync();
        await using var app = Approving(postgres);
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t-{Guid.NewGuid():N}";
        var line = await NoteAsync(dispatcher, tenant);
        await ApproveAsync(postgres, Receipt((await dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct)).Error), Ada.Subject);

        var both = await Task.WhenAll(dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct), dispatcher.SendAsync(new ForgetTally(line, tenant), Ada, Ct));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.ApprovalRequired);
    }

    [Fact]
    public async Task Sent_from_inside_another_call_or_by_the_platform_it_needs_its_own_approval_and_it_is_never_a_job()
    {
        await using var postgres = await WithApprovalsAsync();
        // Opened beyond staff, so the app's own write and the platform reach it: the approval holds them as it holds staff.
        await using var app = Host(postgres, o => o.BeyondStaff<ForgetTally>(), s => s.AddScoped<IApprovals, TableApprovals>());
        await app.StartAsync(Ct);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var tenant = $"i-{Guid.NewGuid():N}";
        var line = await NoteAsync(dispatcher, tenant);
        var member = new Member($"ada@{tenant}", tenant);

        var nested = await dispatcher.SendAsync(new ForgetFrom(line, tenant), member, Ct);
        var platform = await dispatcher.SendAsync(new ForgetTally(line, tenant), new SystemPrincipal("levee.test"), Ct);
        var enqueued = await dispatcher.SendAsync(new ForgetLater(line, tenant), member, Ct);

        var once = await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.SendOnceAsync(new ForgetTally(line, tenant), member, tenant, "once", Ct));

        Assert.Equal(LeveeErrors.ApprovalRequired, nested.Error?.Code);
        Assert.Equal(LeveeErrors.ApprovalRequired, platform.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, enqueued.Error?.Code);
        Assert.Contains("sent once by a claim", once.Message, StringComparison.Ordinal);
        Assert.True(await KeptAsync(postgres, line));
    }

    internal static async Task<bool> KeptAsync(LeveePostgres postgres, Guid line)
    {
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select exists (select from public.levee_tally_note where id = @id)", owner);
        read.Parameters.AddWithValue("id", line);
        return (bool)(await read.ExecuteScalarAsync(Ct))!;
    }

    // Out of the generator's sight, as a handler the Host registers by hand is.
    private sealed class CountTallyElsewhere : IOperationHandler<CountTallyIn, long>
    {
        public Task<Result<long>> HandleAsync(CountTallyIn operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<long>>(0L);
    }
}
