using System.Net;
using System.Security.Cryptography;
using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A held connection as its row moves, its tables change and its holder is long: what was kept under one binding stays that
/// binding's, a proof holds as long as what it read, and nothing of a sibling's holds back or reaches another's.
/// </summary>
public sealed partial class InboundHeldTests
{
    /// <summary>An owner's transaction left open, reaching every scope and holder, holding what it took until the test ends it; its backend's pid.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction, int Pid)> OpenOwnerAsync(Database db, string sql)
    {
        var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var across = new NpgsqlCommand("select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", connection, transaction))
        {
            await across.ExecuteNonQueryAsync(Ct);
        }
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }
        return (connection, transaction, connection.ProcessID);
    }

    /// <summary>Until another backend waits on <paramref name="pid"/>.</summary>
    private static async Task BlockedByAsync(Database db, int pid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while ((long)(await OwnerAsync(db.Owner, $"select count(*) from pg_stat_activity a where {pid} = any(pg_blocking_pids(a.pid))"))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Nothing waited on the owner's transaction.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>
    /// A line moved from agent 7 to agent 8 and back: agent 7's binding is the connection it was, so an event it kept is the
    /// one processed and the same id is its duplicate, whatever key signed it; agent 8's is refused as moved. A different
    /// account for agent 7 is a new line.
    /// </summary>
    [Fact]
    public async Task A_line_given_back_to_its_earlier_agent_is_that_agents_connection_again()
    {
        var db = await DatabaseAsync();
        await using (var idle = await StartAsync(db, works: false))
        {
            var (line, sevenKey) = await LineAsync(idle, Seven);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, sevenKey, "b1", new AgentBody(Tenant, "first")));
            var eightKey = await GiveAsync(idle, line, "agent:8");
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, eightKey, "b1", new AgentBody(Tenant, "to eight")));
            var again = await GiveAsync(idle, line, "agent:7");
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, again, "b1", new AgentBody(Tenant, "second")));
            Assert.Equal(2L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'b1'"));
        }
        await using var host = await StartAsync(db);

        Assert.Equal("agent:7=processed,agent:8=refused|inbound.binding_changed", await SettledAsync(db, "b1", count: 2));
        Assert.Equal("agents:b1@agent:7:first", await HooksAsync(db));
    }

    /// <summary>
    /// A child table held by holder while a poll's page is being kept: the table is held against the change before it's proven, so
    /// the poll reads it as held once the change commits, and a sibling's child named under agent 7's line is never kept for it.
    /// </summary>
    [Fact]
    public async Task A_child_table_held_while_a_page_is_kept_is_proven_as_it_is_read()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven);
        await OwnerAsync(db.Owner, $"insert into agent_tags values (gen_random_uuid(), '{line}', 'acme', 'agent:8', 'raced')");
        var gate = (At: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        AgentPoll.Gates["raced"] = gate;
        var polling = host.PollAsync(line, "raced", "agent-tags");
        await gate.At.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var (connection, holding, pid) = await OpenOwnerAsync(db, LeveeSchema.HolderIsolation("agent_tags", "agent"));
        await using (connection)
        {
            try
            {
                gate.Go.SetResult();
                await BlockedByAsync(db, pid);
                await holding.CommitAsync(Ct);
            }
            finally
            {
                gate.Go.TrySetResult();
            }
        }

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'evt-raced'"));
        Assert.Equal("none", await OwnerAsync(db.Owner, "select coalesce(cursor, 'none') from levee_inbound_cursor where source = 'agent-tags' and child = 'raced'"));
    }

    /// <summary>
    /// A held line's holder moved to another column while a poll's page is being kept: the root's table is held against the
    /// change before it's proven, so the poll reads the line as agent 8's once the change commits, and keeps nothing for agent 7.
    /// </summary>
    [Fact]
    public async Task A_held_roots_holder_moved_to_another_column_while_a_page_is_kept_is_proven_as_it_is_read()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven, number: "swapped");
        var gate = (At: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        AgentPoll.Gates["swapped"] = gate;
        var polling = host.PollAsync(line, "swapped");
        await gate.At.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var (connection, holding, pid) = await OpenOwnerAsync(db, $"""
            alter table agent_lines add column assignee text;
            update agent_lines set assignee = 'agent:8' where id = '{line}';
            {LeveeSchema.HolderIsolation("agent_lines", "assignee")}
            """);
        await using (connection)
        {
            try
            {
                gate.Go.SetResult();
                await BlockedByAsync(db, pid);
                await holding.CommitAsync(Ct);
            }
            finally
            {
                gate.Go.TrySetResult();
            }
        }

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'evt-swapped'"));
        Assert.Equal("none", await OwnerAsync(db.Owner, "select coalesce(cursor, 'none') from levee_inbound_cursor where source = 'agent-numbers' and child = 'swapped'"));
    }

    /// <summary>
    /// A held socket's line whose holder moved to another column, none in it, after the Host proved the table: the line is the
    /// scope's now, which agent 7's own transaction still reads, so its credential's fence proves the table again as it holds the
    /// row, and agent 7's adapter is handed nothing.
    /// </summary>
    [Fact]
    public async Task A_held_sockets_line_whose_holder_moved_to_another_column_hands_its_adapter_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven);
        var gate = (At: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        AgentSockets.Gates[line] = gate;
        var holding = host.HoldAsync(line);
        await gate.At.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await OwnerAsync(db.Owner, $"""
            alter table agent_lines add column assignee text;
            {LeveeSchema.HolderIsolation("agent_lines", "assignee")}
            """);
        gate.Go.SetResult();

        Assert.Equal(HoldEnd.Superseded, await holding);
        Assert.False(AgentSockets.Opened.ContainsKey(line));
    }

    /// <summary>
    /// A child named as agent 7's under its line but another's (a sibling's, or another scope's), held by another transaction past
    /// the role's lock timeout: agent 7's poll never waits for it.
    /// </summary>
    [Theory]
    [InlineData("acme", "agent:8")]
    [InlineData("other", "agent:7")]
    public async Task Another_owners_child_held_by_another_transaction_holds_back_no_poll(string tenant, string agent)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"alter role app in database {new NpgsqlConnectionStringBuilder(db.Owner).Database} set lock_timeout = '200ms'");
        await using var host = await StartAsync(db, works: false);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven, number: "n7");
        var stray = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"insert into agent_numbers values ('{stray}', '{line}', '{tenant}', '{agent}', 'n7')");

        var (connection, holding, _) = await OpenOwnerAsync(db, $"select 1 from agent_numbers where id = '{stray}' for update");
        await using (connection)
        {
            await using (var locked = new NpgsqlCommand("select count(*) from pg_locks where pid = pg_backend_pid() and locktype = 'transactionid'", connection, holding))
            {
                Assert.Equal(1L, await locked.ExecuteScalarAsync(Ct));
            }
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line, "n7"));
            await holding.RollbackAsync(Ct);
        }
        Assert.Equal(1L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'evt-n7' and bound_holder = 'agent:7'"));
    }

    /// <summary>
    /// An agent whose holder is long, much of it what a URI escapes: its webhook, poll and socket are kept and processed, their
    /// namespace naming a digest of it where an index keys them, the receipt the holder itself.
    /// </summary>
    [Fact]
    public async Task A_long_holders_delivery_cursor_and_claim_are_kept_and_processed()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        const string Marks = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789/?#[]@!$&'()*+,;= ";
        var random = new Random(17);
        var holder = "agent:" + new string([.. Enumerable.Range(0, 2200).Select(_ => Marks[random.Next(Marks.Length)])]);
        var (line, key) = await LineAsync(host, new TenantAgent("agent-long@acme", Tenant, holder));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "long1", new AgentBody(Tenant, "long")));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal(HoldEnd.Ended, await host.HoldAsync(line));

        Assert.Equal("held=processed", (await SettledAsync(db, "long1")).Replace(holder, "held", StringComparison.Ordinal));
        Assert.Equal("held=processed", (await SettledAsync(db, "evt-poll")).Replace(holder, "held", StringComparison.Ordinal));
        Assert.Equal("held=processed", (await SettledAsync(db, $"sock-{line:N}")).Replace(holder, "held", StringComparison.Ordinal));
        Assert.Equal(holder, await OwnerAsync(db.Owner, "select bound_holder from levee_inbound where event_key = 'long1'"));
        Assert.Equal(1L, await OwnerAsync(db.Owner, $"select count(*) from levee_inbound_socket where namespace like '%@holder:{PostgresInboundRoots.HolderDigest(holder)}@%'"));
    }

    [Fact]
    public void A_holders_digest_is_its_utf8_sha256_in_lower_hex() =>
        Assert.Equal("8f629dcbcc75e79aa1bb75051d39cd94dbefc9e23c954ebec01635526308db99", PostgresInboundRoots.HolderDigest("agent:7"));

    /// <summary>
    /// A held line given to the project between the webhook's read that found it and the one that opens its keys, signed with the
    /// project's new key: 401, nothing kept, and none of the row's keys opened for agent 7's connection.
    /// </summary>
    [Fact]
    public async Task A_webhook_to_a_line_that_left_its_agent_after_it_was_found_opens_nothing()
    {
        var db = await DatabaseAsync();
        var gate = new RootsGate();
        await using var host = await StartAsync(db, works: false, gate: gate);
        var (line, _) = await LineAsync(host, Seven);
        var projects = RandomNumberGenerator.GetBytes(24);
        var heard = (await _heard.AtLeastAsync(0)).Count;
        gate.Line = line;

        var posting = PostAsync(host, line, projects, "left1", new AgentBody(Tenant, "moved"));
        await gate.At.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        try
        {
            var given = await host.Dispatcher.SendAsync(new GiveAgentLine(Tenant, line, null, "whsec_" + Convert.ToBase64String(projects)), Project, Ct);
            Assert.True(given.IsSuccess, given.IsSuccess ? "" : given.Error.Message);
        }
        finally
        {
            gate.Go.TrySetResult();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await posting);
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'left1'"));
        await Task.Delay(500, Ct);
        Assert.Equal(heard, (await _heard.AtLeastAsync(0)).Count);
    }

    /// <summary>
    /// A delivery's binding restored onto a caller holding another holder than it was accepted under: a send is refused before its
    /// handler, as one held to its binding's holder isn't.
    /// </summary>
    [Fact]
    public async Task A_restored_delivery_binding_refuses_a_caller_holding_another_holder()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        var bound = new DeliveryBound($"public.agent_lines/{line:D}@holder:{PostgresInboundRoots.HolderDigest("agent:7")}@scope:acme", Tenant, null, null, null, "agent:7");
        JobPrincipal Restored(string holder)
        {
            var caller = new JobPrincipal($"connection/agents/public.agent_lines/{line:D}", System: false, Tenant) { Holder = holder };
            bound.Hold(caller);
            return caller;
        }

        var refused = await host.Dispatcher.SendAsync(new RecordAgentHook(Tenant, "agents", "r8", "as eight"), Restored("agent:8"), Ct);
        var held = await host.Dispatcher.SendAsync(new RecordAgentHook(Tenant, "agents", "r7", "as seven"), Restored("agent:7"), Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, refused.IsSuccess ? null : refused.Error.Code);
        Assert.True(held.IsSuccess, held.IsSuccess ? "" : held.Error.Message);
        Assert.Equal("agents:r7@agent:7:as seven", await HooksAsync(db));
    }

    /// <summary>A held receipt is restored by the holder it keeps, whatever its namespace spells after its row's key.</summary>
    [Fact]
    public async Task A_kept_delivery_is_found_by_the_holder_its_receipt_keeps()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(host, Seven);
        var source = host.Source("agents");
        await using var scope = host.App.Services.CreateAsyncScope();

        var (found, unrooted) = await source.ConnectKeptAsync(scope.ServiceProvider, host.Dispatcher, line.ToString("D"),
            InboundBinding.Kept($"public.agent_lines/{line:D}@opaque", Tenant, null, null, "agent:7"), keyed: false, Ct);

        Assert.False(unrooted);
        Assert.Equal("agent:7", found?.Binding.Holder);
    }

    /// <summary>A held socket's claim renewed only while its line is still its agent's: given to the project, it isn't.</summary>
    [Fact]
    public async Task A_held_sockets_renewal_ends_once_its_line_left_its_agent()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(host, Seven);
        var holder = host.App.Services.GetRequiredService<InboundSocketHolder>();
        var hold = await holder.TakeAsync(host.Source("agent-sockets"), line, null, TimeSpan.FromMinutes(5), TimeSpan.FromHours(1), Ct);
        Assert.NotNull(hold);
        Assert.True(await holder.RenewAsync(hold!, TimeSpan.FromMinutes(5), Ct));

        await GiveAsync(host, line, null);

        Assert.False(await holder.RenewAsync(hold!, TimeSpan.FromMinutes(5), Ct));
    }

    /// <summary>
    /// An inbox whose holder column was changed by hand: the Host doesn't start, naming what it is; reinstalled, the column is a
    /// nullable text again, what it kept is kept, and an unheld line's delivery is kept and processed.
    /// </summary>
    [Theory]
    [InlineData("set not null", "text not null")]
    [InlineData("type character varying(8)", "character varying(8)")]
    public async Task An_inbox_whose_holder_was_changed_doesnt_start_and_reinstalled_keeps_both_kinds_of_delivery(string change, string shape)
    {
        var db = await DatabaseAsync();
        await using (var idle = await StartAsync(db, works: false))
        {
            var (held, heldKey) = await LineAsync(idle, Seven);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, held, heldKey, "k7", new AgentBody(Tenant, "kept")));
        }
        await OwnerAsync(db.Owner, $"alter table levee_inbound alter column bound_holder {change}");

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(db));
        Assert.Contains($"public.levee_inbound.bound_holder is {shape}", refused.ToString(), StringComparison.Ordinal);

        await OwnerAsync(db.Owner, PostgresFixture.Modules);
        Assert.Equal("text|false", await OwnerAsync(db.Owner,
            "select format_type(atttypid, atttypmod) || '|' || attnotnull from pg_attribute where attrelid = 'levee_inbound'::regclass and attname = 'bound_holder'"));
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host, Project);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "u1", new AgentBody(Tenant, "unheld")));
        Assert.Equal("none=processed", await SettledAsync(db, "u1"));
        Assert.Equal("agent:7=processed", await SettledAsync(db, "k7"));
    }

    /// <summary>
    /// Hosts that proved <c>agent_lines</c> unheld, then the table held by holder: the fan-out over an unheld table's root and the
    /// held one's, and the socket supervisor, each on its own warm Host, list agent 7's line as held and sweep none of what it keeps.
    /// </summary>
    [Fact]
    public async Task A_warm_hosts_fan_out_and_supervisor_list_a_line_held_since_and_sweep_nothing_it_keeps()
    {
        var db = await DatabaseAsync();
        AgentPoll.Tenant = Tenant;
        var team = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"insert into team_lines values ('{team}', 'acme', true)");
        await using var fanning = await StartAsync(db, works: false);
        await using var supervising = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(fanning, Seven);
        await OwnerAsync(db.Owner, $"drop policy {LeveeSchema.HolderPolicy} on agent_lines");
        await fanning.App.Services.GetRequiredService<InboundPoller>().ListAsync(fanning.Source("team-polls"), Ct);
        await supervising.App.Services.GetRequiredService<InboundPoller>().ListAsync(supervising.Source("agent-sockets"), Ct);
        await OwnerAsync(db.Owner, LeveeSchema.HolderIsolation("agent_lines", "agent"));
        var held = $"public.agent_lines/{line:D}@holder:{PostgresInboundRoots.HolderDigest("agent:7")}@scope:acme";
        await using (var seeding = await StartAsync(db, works: false))
        {
            var poller = seeding.App.Services.GetRequiredService<InboundPoller>();
            Assert.Equal(PollEnd.Accepted, await poller.PollAsync(seeding.Source("team-polls"), team, "team", null, null, Ct));
            Assert.Equal(PollEnd.Accepted, await poller.PollAsync(seeding.Source("team-polls"), line, "agent", held, null, Ct));
            Assert.Equal(HoldEnd.Ended, await seeding.HoldAsync(line));
        }

        // Their next poll due now, so the fan-out gives each its job.
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set next_at = null where source = 'team-polls'");

        var polls = await fanning.App.Services.GetRequiredService<InboundPoller>().DueAsync(fanning.Source("team-polls"), Ct);
        var due = await supervising.App.Services.GetRequiredService<InboundSocketHolder>().SuperviseAsync(supervising.Source("agent-sockets"), Ct);

        Assert.Equal([(line, "agent", held), (team, "team", $"public.team_lines/{team:D}@scope:acme")],
            polls.Select(p => (p.Key, p.Root, p.Namespace)).OrderBy(p => p.Root, StringComparer.Ordinal));
        Assert.Equal($"{held}=page-1,public.team_lines/{team:D}@scope:acme=page-1", await OwnerAsync(db.Owner,
            "select string_agg(namespace || '=' || coalesce(cursor, 'none'), ',' order by namespace) from levee_inbound_cursor where source = 'team-polls'"));
        Assert.Equal([line], due);
        Assert.Equal(held, await OwnerAsync(db.Owner, "select string_agg(namespace, ',') from levee_inbound_socket where source = 'agent-sockets'"));
    }

    /// <summary>
    /// Each of 0.17.0's holder accepts missing: the webhook's is every source's, a poll's and a socket's only where a source polls
    /// or holds one.
    /// </summary>
    [Theory]
    [InlineData("webhook", false, false, true)]
    [InlineData("poll", false, false, false)]
    [InlineData("poll", true, false, true)]
    [InlineData("socket", false, false, false)]
    [InlineData("socket", false, true, true)]
    public async Task A_holder_accept_missing_is_said_where_a_source_calls_it(string accept, bool polled, bool socket, bool said)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"drop function {accept switch
        {
            "webhook" => InboundSchema.HolderAccept("public"),
            "poll" => InboundSchema.PollHolderAccept("public"),
            _ => InboundSchema.SocketHolderAccept("public"),
        }}");
        await using var app = new DbContext(new DbContextOptionsBuilder().UseNpgsql(db.App).Options);

        var missing = await InboxChecksAtStart.MissingAsync(app, ["agents"], polled, socket, Ct);

        if (said)
        {
            Assert.Contains("inbox is from before 0.17.0, which binds a delivery to the holder", missing, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(missing);
        }
    }
}
