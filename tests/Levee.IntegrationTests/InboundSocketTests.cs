using System.Net;
using System.Security.Cryptography;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's socket held open, as the inbox sees it, as the app's role: one holder's claim at a time covering envelope after
/// envelope, each kept in a transaction that holds the root and the claim, and a superseded holder's kept nothing and answered
/// nothing it could acknowledge.
/// </summary>
public sealed class InboundSocketTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Term = TimeSpan.FromHours(1);

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-socket-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, HttpClient Http, Dispatcher Dispatcher, InboundSocketHolder Holder, InboundSource Source) : IAsyncDisposable
    {
        public Task<SocketHold?> TakeAsync(Guid line, Guid? over = null, TimeSpan? lease = null) => Holder.TakeAsync(Source, line, over, lease ?? Lease, Term, Ct);

        public Task<SocketAnswer> AcceptAsync(SocketHold hold, string eventId, string? cursor = null, string? body = null, string project = "acme") =>
            Holder.AcceptAsync(hold, eventId, Encoding.UTF8.GetBytes(body ?? Body(eventId, project)), cursor, Ct);

        public IInboundQueue Queue => App.Services.GetRequiredService<IInboundQueue>();

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private static string Body(string eventId, string project = "acme") =>
        System.Text.Json.JsonSerializer.Serialize(new HookBody(project, null, $"socket {eventId}"), System.Text.Json.JsonSerializerOptions.Web);

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_socket_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {InboundRootsDb.Sql}
            {PostgresFixture.Held<InboundRootsDb>()}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('acme', 'org-a'), ('rocket', 'org-a');
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task<object?> OwnerAsync(string owner, string sql, bool across = false)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        if (across)
        {
            await using var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction);
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private static Task<object?> AcrossAsync(Database db, string sql) => OwnerAsync(db.Owner, sql, across: true);

    /// <summary>The projects' vendor, its connection a project's line with a webhook key, and no poll: a socket's source needs none.</summary>
    private async Task<Host> StartAsync(Database db)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-socket-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, HookLineAccess>();
        builder.Services.AddScoped<IHookLines, EfHookLines>();
        builder.Services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o =>
            o.ConnectFrom<ProjectLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled));
        var app = builder.Build();
        app.MapLeveeWebhook<ProjectHooks>("/webhooks/projects/{connection}");
        await app.StartAsync(Ct);
        return new(app, app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>(), app.Services.GetRequiredService<InboundSocketHolder>(),
            app.Services.GetServices<InboundSource>().Single());
    }

    /// <summary>A project's line, connected with a webhook key, or with none.</summary>
    private static async Task<(Guid Line, byte[] Key)> LineAsync(Host host, string project = "acme", bool keyed = true)
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        var line = Guid.CreateVersion7();
        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("project", line, "connect", project, keyed ? "whsec_" + Convert.ToBase64String(bytes) : null), Setup, Ct))
            .IsSuccess);
        return (line, bytes);
    }

    /// <summary>The source's deliveries, each its key and the way it came in, oldest first.</summary>
    private static async Task<string> ReceiptsAsync(Database db) =>
        (string)(await OwnerAsync(db.Owner,
            "select coalesce(string_agg(event_key || ':' || via, ',' order by received_at, event_key), '') from levee_inbound where source = 'projects'"))!;

    /// <summary>Each delivery's key, how many times a copy took its place, and its processing jobs.</summary>
    private static async Task<string> KeptAsync(Database db) =>
        (string)(await OwnerAsync(db.Owner,
            "select coalesce(string_agg(i.event_key || '|' || i.reopened || '|' || (select count(*) from oxbow_job j where j.kind = 'levee_inbound' and j.args ->> 'receipt' = i.id::text), "
            + "',' order by i.event_key), '') from levee_inbound i"))!;

    private static async Task<string> SettledAsync(Database db, string eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var state = (string)(await OwnerAsync(db.Owner,
                $"select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = '{eventId}'"))!;
            if (state != "" || DateTime.UtcNow > deadline)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
    }

    private static async Task<string> HooksAsync(Database db) =>
        (string)(await AcrossAsync(db, "select coalesce(string_agg(scope || ':' || source || ':' || event_id || ':' || body, ',' order by event_id), '') from hooks"))!;

    /// <summary>A transaction of the app's role, marked as Levee marks its own as the platform, left open for the test to commit.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> OpenAsAppAsync(Database db)
    {
        var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var mark = new NpgsqlCommand($"select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true), set_config('levee.platform', 'on', true)",
            connection, transaction);
        await mark.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private static async Task<string?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object?[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var p in parameters)
        {
            command.Parameters.Add(p as NpgsqlParameter ?? new NpgsqlParameter { Value = p ?? DBNull.Value });
        }
        return (await command.ExecuteScalarAsync(Ct))?.ToString();
    }

    private static NpgsqlParameter Text(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text };

    /// <summary>The hold's accept of <paramref name="eventId"/>, sent by hand in a transaction the test commits.</summary>
    private static Task<string?> AcceptByHandAsync(Host host, NpgsqlConnection connection, NpgsqlTransaction transaction, SocketHold hold, string eventId,
        string? from = null, string? next = null) =>
        ScalarAsync(connection, transaction,
            "select public.levee_inbound_socket_accept($1::regclass, 'projects', $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, null, null, 'default', 5)::text",
            host.Queue.Table, hold.Namespace, hold.Claim, Text(from), Text(next), Guid.CreateVersion7(), eventId,
            InboxEntry.Payload(host.Queue.Seal!, Encoding.UTF8.GetBytes(Body(eventId))), hold.Connection.ToString("D"), hold.Connected.Caller.Subject,
            hold.Connected.Binding.Scope);

    /// <summary>Waits until a statement matching <paramref name="like"/> waits on a lock.</summary>
    private static async Task WaitingAsync(Database db, string like)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((long)(await OwnerAsync(db.Owner, $"select count(*) from pg_stat_activity where wait_event_type = 'Lock' and query like '%{like}%'"))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Nothing waited: {like}.");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task A_stale_holders_already_seen_event_is_answered_nothing_to_acknowledge_and_the_current_holders_duplicate_is()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "s1"));
        var b = (await host.TakeAsync(line, over: a.Claim))!;

        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "s1"));
        Assert.Equal(SocketAnswer.Duplicate, await host.AcceptAsync(b, "s1"));

        Assert.Equal("processed", await SettledAsync(db, "s1"));
        Assert.Equal("s1:socket", await ReceiptsAsync(db));
        Assert.Equal("s1|0|1", await KeptAsync(db));
        Assert.Equal("acme:projects:s1:socket s1", await HooksAsync(db));
    }

    [Fact]
    public async Task A_stale_holders_new_event_is_refused_and_nothing_is_kept()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        var b = (await host.TakeAsync(line, over: a.Claim))!;

        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "s2"));

        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal(0L, (long)(await OwnerAsync(db.Owner, "select count(*) from oxbow_job where kind = 'levee_inbound'"))!);
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "s2"));
        Assert.Equal("processed", await SettledAsync(db, "s2"));
    }

    [Fact]
    public async Task One_holder_accepts_envelope_after_envelope_under_one_claim_and_its_successor_resumes_from_the_last_cursor_committed()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Null(a.Cursor);

        foreach (var n in new[] { 1, 2, 3 })
        {
            Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, $"e{n}", cursor: $"{n}"));
        }
        Assert.Equal(SocketAnswer.Duplicate, await host.AcceptAsync(a, "e2"));
        var b = (await host.TakeAsync(line, over: a.Claim))!;

        Assert.Equal("3", a.Cursor);
        Assert.Equal("3", b.Cursor);
        Assert.Equal("e1:socket,e2:socket,e3:socket", await ReceiptsAsync(db));
    }

    /// <summary>
    /// The envelope after the last kept fails before its commit: the hold holds no longer, so the next can't move the cursor past
    /// it, and the successor resumes from the cursor that committed.
    /// </summary>
    [Fact]
    public async Task An_envelope_that_isnt_kept_spends_its_hold_and_the_successor_resumes_from_before_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        await OwnerAsync(db.Owner, """
            create function fail_e11() returns trigger language plpgsql as $$ begin raise exception 'e11 isn''t kept'; end $$;
            create trigger fail_e11 before insert on levee_inbound for each row when (new.event_key = 'e11') execute function fail_e11();
            """);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "e10", cursor: "10"));

        Assert.Equal(SocketAnswer.Unavailable, await host.AcceptAsync(a, "e11", cursor: "11"));
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "e12", cursor: "12"));
        Assert.False(await host.Holder.RenewAsync(a, Lease, Ct));

        Assert.Equal("10", (await host.TakeAsync(line, over: a.Claim))!.Cursor);
        Assert.Equal("e10:socket", await ReceiptsAsync(db));
    }

    [Fact]
    public async Task An_accept_whose_cursor_isnt_the_one_kept_keeps_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "e1", cursor: "1"));

        var (connection, transaction) = await OpenAsAppAsync(db);
        await using (connection)
        {
            var stale = await AcceptByHandAsync(host, connection, transaction, a, "e2", from: null, next: "2");
            await transaction.CommitAsync(Ct);
            Assert.Equal("""{"held": false}""", stale);
        }
        Assert.Equal("e1:socket", await ReceiptsAsync(db));
    }

    [Fact]
    public async Task A_handover_waits_for_an_accept_in_flight_which_is_kept_and_the_old_holders_next_is_refused()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        var (connection, transaction) = await OpenAsAppAsync(db);
        Task<SocketHold?> taking;
        await using (connection)
        {
            Assert.Contains("\"held\": true", await AcceptByHandAsync(host, connection, transaction, a, "f1"), StringComparison.Ordinal);
            taking = host.TakeAsync(line, over: a.Claim);
            await WaitingAsync(db, "levee_inbound_socket_take");
            Assert.False(taking.IsCompleted);
            await transaction.CommitAsync(Ct);
        }

        var b = await taking;

        Assert.NotNull(b);
        Assert.Equal("f1:socket", await ReceiptsAsync(db));
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "f2"));
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "f2"));
    }

    [Fact]
    public async Task An_accept_waiting_on_a_handover_in_flight_is_refused_and_leaves_the_delivery_as_it_was()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "g1", cursor: "1"));
        var before = (string)(await OwnerAsync(db.Owner, "select last_received_at::text from levee_inbound where event_key = 'g1'"))!;
        var (connection, transaction) = await OpenAsAppAsync(db);
        Task<SocketAnswer> accepting;
        await using (connection)
        {
            Assert.NotNull(await ScalarAsync(connection, transaction, "select public.levee_inbound_socket_take('projects', $1, $2, $3, '1 minute', '1 hour')::text",
                a.Namespace, line.ToString("D"), a.Claim));
            accepting = host.AcceptAsync(a, "g1", cursor: "2");
            await WaitingAsync(db, "levee_inbound_socket_accept");
            Assert.False(accepting.IsCompleted);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(SocketAnswer.Superseded, await accepting);
        Assert.Equal(before, (string)(await OwnerAsync(db.Owner, "select last_received_at::text from levee_inbound where event_key = 'g1'"))!);
        Assert.Equal("g1|0|1", await KeptAsync(db));
        Assert.Equal("1", (string)(await OwnerAsync(db.Owner, "select cursor from levee_inbound_socket"))!);
    }

    /// <summary>The claim's row locked by another transaction that changes nothing, held open as the test says.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> BlockAsync(Database db)
    {
        var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var block = new NpgsqlCommand("select 1 from levee_inbound_socket for update", connection, transaction);
        await block.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    [Fact]
    public async Task An_accept_cancelled_while_another_is_in_flight_spends_the_hold()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        var (connection, transaction) = await BlockAsync(db);
        Task<SocketAnswer> first;
        await using (connection)
        {
            first = host.AcceptAsync(a, "c1", cursor: "1");
            await WaitingAsync(db, "levee_inbound_socket_accept");
            using var waited = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Holder.AcceptAsync(a, "c2", Encoding.UTF8.GetBytes(Body("c2")), "2", waited.Token));
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(SocketAnswer.Accepted, await first);
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "c3", cursor: "3"));
        Assert.Equal("c1:socket", await ReceiptsAsync(db));
        Assert.Equal("1", (await host.TakeAsync(line, over: a.Claim))!.Cursor);
    }

    [Fact]
    public async Task A_release_racing_an_accept_that_commits_still_ends_the_hold()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        var (connection, transaction) = await BlockAsync(db);
        Task<SocketAnswer> accepting;
        Task releasing;
        await using (connection)
        {
            accepting = host.AcceptAsync(a, "q1");
            await WaitingAsync(db, "levee_inbound_socket_accept");
            releasing = host.Holder.ReleaseAsync(a, Ct);
            await WaitingAsync(db, "levee_inbound_socket_release");
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(SocketAnswer.Accepted, await accepting);
        await releasing;
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "q2"));
        Assert.False(await host.Holder.RenewAsync(a, Lease, Ct));
        Assert.NotNull(await host.TakeAsync(line));
    }

    /// <summary>
    /// A lock that changes nothing gives no new row to read again: the claim is judged on the clock once the wait ends, so one
    /// that lapsed meanwhile keeps nothing and isn't revived, whether the blocker committed or rolled back.
    /// </summary>
    [Fact]
    public async Task An_accept_or_renew_that_waited_past_its_lease_keeps_nothing_and_revives_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var lease = TimeSpan.FromSeconds(2);
        var a = (await host.TakeAsync(line, lease: lease))!;
        var (connection, transaction) = await BlockAsync(db);
        Task<SocketAnswer> accepting;
        await using (connection)
        {
            accepting = host.AcceptAsync(a, "l1");
            await WaitingAsync(db, "levee_inbound_socket_accept");
            await Task.Delay(lease + TimeSpan.FromMilliseconds(500), Ct);
            await transaction.CommitAsync(Ct);
        }
        Assert.Equal(SocketAnswer.Superseded, await accepting);

        var b = (await host.TakeAsync(line, lease: lease))!;
        (connection, transaction) = await BlockAsync(db);
        Task<bool> renewing;
        await using (connection)
        {
            renewing = host.Holder.RenewAsync(b, Lease, Ct);
            await WaitingAsync(db, "levee_inbound_socket_renew");
            await Task.Delay(lease + TimeSpan.FromMilliseconds(500), Ct);
            await transaction.RollbackAsync(Ct);
        }

        Assert.False(await renewing);
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("False", (string)(await OwnerAsync(db.Owner, "select (claimed_until > clock_timestamp())::text from levee_inbound_socket"))!, ignoreCase: true);
    }

    [Fact]
    public async Task A_claim_held_is_taken_only_over_its_own_token_and_one_released_or_lapsed_by_anyone()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;

        Assert.Null(await host.TakeAsync(line));
        Assert.Null(await host.TakeAsync(line, over: Guid.CreateVersion7()));
        Assert.True(await host.Holder.RenewAsync(a, Lease, Ct));
        await host.Holder.ReleaseAsync(a, Ct);
        var b = (await host.TakeAsync(line, lease: TimeSpan.FromSeconds(1)))!;
        Assert.False(await host.Holder.RenewAsync(a, Lease, Ct));
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);

        Assert.False(await host.Holder.RenewAsync(b, Lease, Ct));
        var c = await host.TakeAsync(line);
        Assert.NotNull(c);
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(b, "h1"));
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(c, "h1"));
        var holder = Assert.Single(await host.Holder.HoldersAsync(host.Source, Ct));
        Assert.Equal((c.Claim, line.ToString("D")), (holder.Claim!.Value, holder.Connection));
    }

    [Fact]
    public async Task Two_successors_over_one_claim_take_it_once_and_the_old_holders_late_renew_and_release_leave_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;

        var taken = await Task.WhenAll(host.TakeAsync(line, over: a.Claim), host.TakeAsync(line, over: a.Claim));

        var b = Assert.Single(taken, t => t is not null)!;
        Assert.False(await host.Holder.RenewAsync(a, Lease, Ct));
        await host.Holder.ReleaseAsync(a, Ct);
        Assert.Equal(b.Claim, Assert.Single(await host.Holder.HoldersAsync(host.Source, Ct)).Claim);
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "t1"));
    }

    [Fact]
    public async Task A_delayed_successor_takes_nothing_once_its_connection_moved_to_another_owner_and_was_taken_there()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        await AcrossAsync(db, $"update project_lines set project = 'rocket' where id = '{line}'");
        var b = (await host.TakeAsync(line))!;

        Assert.Null(await host.TakeAsync(line, over: a.Claim));

        Assert.Equal(SocketAnswer.Changed, await host.AcceptAsync(a, "m1"));
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "m1", project: "rocket"));
        Assert.Equal("processed", await SettledAsync(db, "m1"));
        Assert.Equal("rocket:projects:m1:socket m1", await HooksAsync(db));
    }

    [Fact]
    public async Task A_delayed_successor_takes_nothing_once_the_claim_was_swept_and_taken_again()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        await OwnerAsync(db.Owner, "delete from levee_inbound_socket");
        var b = (await host.TakeAsync(line))!;

        Assert.Null(await host.TakeAsync(line, over: a.Claim));

        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "w1"));
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "w1"));
    }

    [Fact]
    public async Task A_connection_left_out_by_where_after_its_take_keeps_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        await AcrossAsync(db, $"update project_lines set enabled = false where id = '{line}'");

        Assert.Equal(SocketAnswer.Changed, await host.AcceptAsync(a, "x1"));
        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "x2"));
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Null(await host.TakeAsync(line, over: a.Claim));
    }

    [Fact]
    public async Task A_sockets_delivery_from_a_root_with_no_webhook_key_is_processed()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host, keyed: false);
        var a = (await host.TakeAsync(line))!;

        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "k1"));

        Assert.Equal("processed", await SettledAsync(db, "k1"));
        Assert.Equal("k1:socket", await ReceiptsAsync(db));
    }

    [Fact]
    public async Task A_sockets_delivery_the_webhook_brings_again_is_one_delivery_processed_once()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "d1"));
        Assert.Equal("processed", await SettledAsync(db, "d1"));

        var posted = await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/projects/{line:D}", key, Body("d1"), "d1"), Ct);

        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.Equal("d1:socket", await ReceiptsAsync(db));
        Assert.Equal("d1|0|1", await KeptAsync(db));
        Assert.Equal("acme:projects:d1:socket d1", await HooksAsync(db));
    }

    [Fact]
    public async Task A_rejected_deliverys_copy_reopens_it_under_the_current_holder_and_never_under_a_stale_one()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        var a = (await host.TakeAsync(line))!;
        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "r1", body: "not json"));
        Assert.Equal("rejected|inbound.unreadable", await SettledAsync(db, "r1"));
        var b = (await host.TakeAsync(line, over: a.Claim))!;

        Assert.Equal(SocketAnswer.Superseded, await host.AcceptAsync(a, "r1"));
        Assert.Equal("r1|0|1", await KeptAsync(db));

        Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(b, "r1"));
        Assert.Equal("r1|1|2", await KeptAsync(db));
        Assert.Equal("processed", await SettledAsync(db, "r1"));
    }

    /// <summary>
    /// An inbox as 0.10.0 left it (0.9.0's check of the way a delivery came in, no socket's claims): the inbound module's install admits a
    /// socket's delivery and grants the runtime role its functions, and the grants after hold it, keeping what was there.
    /// </summary>
    [Fact]
    public async Task An_inbox_from_before_its_sockets_admits_one_once_upgraded_and_granted_and_keeps_what_it_had()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, max_attempts, via)
              values (gen_random_uuid(), 'old', 'ns', 'vendor', 'old_webhook', 'c', 's', 5, 'webhook'),
                     (gen_random_uuid(), 'old', 'ns', 'vendor', 'old_poll', 'c', 's', 5, 'poll');
            drop function {string.Join(", ", InboundSchema.InboundSocketFunctions("public"))}, levee_inbound_socket_guard(), levee_inbound_socket_held(text, text, uuid);
            drop table levee_inbound_socket;
            alter table levee_inbound drop constraint {InboundSchema.InboundViaCheck};
            alter table levee_inbound add constraint levee_inbound_via_check check (via in ('webhook', 'poll'));
            """);
        Assert.Equal(InboundSchema.LegacyInboundViaCheck, (string)(await OwnerAsync(db.Owner,
            "select pg_get_constraintdef(oid) from pg_constraint where conname = 'levee_inbound_via_check'"))!);

        // Deparsed with every identifier quoted, the old check still reads as 0.9.0's.
        await OwnerAsync(db.Owner, "set quote_all_identifiers = on;\n" + PostgresFixture.Modules);
        await OwnerAsync(db.Owner, "set quote_all_identifiers = on;\n" + PostgresFixture.Modules);

        await using (var host = await StartAsync(db))
        {
            var (line, _) = await LineAsync(host);
            var a = (await host.TakeAsync(line))!;
            Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "u1"));
            // Its job done first: the grants lock what the job writes, in another order.
            Assert.Equal("processed", await SettledAsync(db, "u1"));
            await OwnerAsync(db.Owner, PostgresFixture.Grants);
            Assert.Equal(SocketAnswer.Accepted, await host.AcceptAsync(a, "u2"));
            Assert.Equal("processed", await SettledAsync(db, "u2"));
        }
        Assert.Equal("old_poll:poll,old_webhook:webhook,u1:socket,u2:socket", (string)(await OwnerAsync(db.Owner,
            "select string_agg(event_key || ':' || via, ',' order by event_key) from levee_inbound"))!);
        Assert.Equal($"{InboundSchema.InboundViaCheck}:CHECK ((via = ANY (ARRAY['webhook'::text, 'poll'::text, 'socket'::text])))", (string)(await OwnerAsync(db.Owner,
            "select string_agg(conname || ':' || pg_get_constraintdef(oid), ',') from pg_constraint where conrelid = 'levee_inbound'::regclass and pg_get_constraintdef(oid) like '%via%'"))!);
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, "update levee_inbound set via = 'other' where event_key = 'u1'"))).SqlState);
        Assert.Equal("false|false", (string)(await OwnerAsync(db.Owner,
            "select has_table_privilege('app', 'levee_inbound_socket', 'select, insert, update, delete')::text || '|' || has_function_privilege('app', 'levee_inbound_socket_guard()', 'execute')::text"))!);
    }
}
