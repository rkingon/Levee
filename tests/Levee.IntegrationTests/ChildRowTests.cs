using System.Reflection;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Levee.Cases;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// An aggregate whose parts are child rows of their own table (the sample's team and its members), as the app's
/// least-privilege role runs it: every change to a member is a change of its team's version.
/// </summary>
public sealed class ChildRowTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Logs _logs = new();

    public void Dispose() => _logs.Dispose();

    /// <summary>What the host logged of a call's failure, for a failed assertion's message.</summary>
    private string Logged => string.Join("\n", _logs.Entries.Where(e => e.Exception is not null).Select(e => e.Exception!.ToString()));

    private IHost Build(Action<IServiceCollection>? more = null, Action<DbContextOptionsBuilder>? before = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) =>
        {
            o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
            before?.Invoke(o);
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        more?.Invoke(builder.Services);
        builder.Logging.AddProvider(_logs);
        return builder.Build();
    }

    /// <summary>Every write of a team's row, counted as the owner sees it: how often a save wrote its root.</summary>
    private async Task CountedAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'team_writes'") == 0)
        {
            await postgres.ExecuteAsync("""
                create table team_writes (team uuid not null);
                create function team_written() returns trigger language plpgsql security definer set search_path = public
                  as $$ begin insert into team_writes values (new.id); return new; end $$;
                create trigger team_written after update on teams for each row execute function team_written();
                """);
        }
    }

    private Task<long> WritesAsync(Guid team) => postgres.CountAsync("select count(*) from team_writes where team = $1", team);

    private Task<string> VersionAsync(Guid team) => postgres.TextAsync("select xmin::text from teams where id = $1", team);

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    /// <summary>A team of the tenant's, formed with the members named.</summary>
    private static async Task<(Guid Team, Guid[] Members)> TeamAsync(Dispatcher dispatcher, string tenant, Member caller, int members)
    {
        var team = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new FormTeam(team, tenant, "crew"), caller, Ct)).IsSuccess);
        var ids = new Guid[members];
        for (var i = 0; i < members; i++)
        {
            ids[i] = Guid.CreateVersion7();
            var added = await dispatcher.SendAsync(new AddMember(team, tenant, ids[i], $"m{i}@example.com"), caller, Ct);
            Assert.True(added.IsSuccess, added.Error?.Message);
        }
        return (team, ids);
    }

    [Fact]
    public async Task Edits_of_two_members_of_one_team_at_once_commit_one_and_refuse_the_other_as_stale()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // Each loads the team, waits until the other has too, then promotes a different member and adds one of its own.
        var edits = await Task.WhenAll(
            dispatcher.SendAsync(new TeamProbe(tenant, team, "promote-held", members[0], mine), ada, Ct),
            dispatcher.SendAsync(new TeamProbe(tenant, team, "promote-held", members[1], theirs), ada, Ct));

        Assert.Single(edits, e => e.IsSuccess);
        AggregateCases.Answered("different-members", Assert.Single(edits, e => !e.IsSuccess));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1 and lead", team));
        // The stale side's whole save rolled back: neither its promotion nor the member it added.
        var (lost, lostMember) = edits[0].IsSuccess ? (theirs, members[1]) : (mine, members[0]);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where id = $1", lost));
        Assert.Equal(3, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
        AggregateCases.Retried("different-members", await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote-held", lostMember, lost), ada, Ct));
    }

    [Fact]
    public async Task Adding_and_removing_a_member_each_move_the_teams_version()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = Guid.CreateVersion7();
        var form = await dispatcher.SendAsync(new FormTeam(team, tenant, "crew"), ada, Ct);
        Assert.True(form.IsSuccess, Logged);
        var formed = form.Value;
        var member = Guid.CreateVersion7();

        var add = await dispatcher.SendAsync(new AddMember(team, tenant, member, "grace@example.com"), ada, Ct);
        Assert.True(add.IsSuccess, Logged);
        var added = add.Value;
        var removed = (await dispatcher.SendAsync(new RemoveMember(team, tenant, member), ada, Ct)).Value;

        Assert.NotEqual(formed.Version, added.Version);
        Assert.NotEqual(added.Version, removed.Version);
        Assert.Equal(removed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), await VersionAsync(team));
        Assert.Empty(removed.Members);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where id = $1", member));
    }

    [Fact]
    public async Task A_team_loads_with_every_member()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 3);

        var read = await dispatcher.SendAsync(new GetTeam(team, tenant), ada, Ct);

        Assert.Equal(members.Order(), read.Value.Members.Select(m => m.Id).Order());
    }

    [Fact]
    public async Task A_save_writes_its_teams_row_once_whether_or_not_the_team_changed_too()
    {
        await CountedAsync();
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 1);

        var before = await WritesAsync(team);
        var renamed = await dispatcher.SendAsync(new TeamProbe(tenant, team, "rename-and-add", null, Guid.CreateVersion7()), ada, Ct);
        var once = await WritesAsync(team);
        var added = await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, Guid.CreateVersion7()), ada, Ct);
        var twice = await WritesAsync(team);
        // Each flush is a save of its own: two writes of the team, the second at the version the first left.
        var flushed = await dispatcher.SendAsync(new TeamProbe(tenant, team, "add-twice", null, Guid.CreateVersion7()), ada, Ct);

        Assert.True(renamed.IsSuccess, renamed.Error?.Message);
        Assert.Equal(before + 1, once);
        Assert.True(added.IsSuccess, added.Error?.Message);
        Assert.Equal(once + 1, twice);
        Assert.True(flushed.IsSuccess, flushed.Error?.Message);
        Assert.Equal(twice + 2, await WritesAsync(team));
        Assert.Equal("renamed", await postgres.TextAsync("select name from teams where id = $1", team));
        Assert.Equal(5, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    [Fact]
    public async Task A_versioned_edit_of_a_member_is_held_to_its_teams_version()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = Guid.CreateVersion7();
        var seen = (await dispatcher.SendAsync(new FormTeam(team, tenant, "crew"), ada, Ct)).Value;
        var member = Guid.CreateVersion7();
        var now = (await dispatcher.SendAsync(new AddMember(team, tenant, member, "grace@example.com"), ada, Ct)).Value;

        var stale = await dispatcher.SendAsync(new PromoteVersioned(tenant, team, member, seen.Version), ada, Ct);
        var current = await dispatcher.SendAsync(new PromoteVersioned(tenant, team, member, now.Version), ada, Ct);

        AggregateCases.Answered("versioned", stale);
        // A versioned call's fresh call carries the version read now.
        AggregateCases.Retried("versioned", current);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where id = $1 and lead", member));
    }

    [Fact]
    public async Task A_versioned_edit_that_adds_a_member_to_another_team_is_refused()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (other, _) = await TeamAsync(dispatcher, tenant, ada, 0);
        var version = uint.Parse(await VersionAsync(team), System.Globalization.CultureInfo.InvariantCulture);

        var refused = await dispatcher.SendAsync(new PromoteVersioned(tenant, team, members[0], version, AlsoAddTo: other), ada, Ct);

        Assert.Equal(ErrorKind.Internal, refused.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where team_id = $1", other));
    }

    [Fact]
    public async Task A_members_change_is_its_teams_history_and_keeps_what_changed_on_the_member()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);
        // Another lead first: a team with a lead keeps one, so its last can't be removed.
        Assert.True((await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", members[1], null), ada, Ct)).IsSuccess);
        var version = uint.Parse(await VersionAsync(team), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True((await dispatcher.SendAsync(new PromoteVersioned(tenant, team, members[0], version), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new RemoveMember(team, tenant, members[0]), ada, Ct)).IsSuccess);

        var history = await dispatcher.SendAsync(new TeamProbe(tenant, team, "history", null, null), ada, Ct);

        Assert.Equal("teams.form,teams.add_member,teams.add_member,probe.team,probe.team_promote_versioned,teams.remove_member", history.Value);
        Task<string> Part(string change, string path) => postgres.TextAsync(
            $"select p.changes #>> '{{{path}}}' from levee_audit_part p where p.root_table = 'teams' and p.root_id = $1 and p.part_table = 'team_members' "
            + "and p.part_id = $2 and p.change = $3", team.ToString(), members[0].ToString(), change);
        // The member's email is personal: the record keeps its marker, never the address.
        Assert.Equal("[personal]", await Part("added", "Email,to"));
        Assert.Equal("false", await Part("added", "Lead,to"));
        Assert.Equal("false", await Part("changed", "Lead,from"));
        Assert.Equal("true", await Part("changed", "Lead,to"));
        Assert.Equal("member", await Part("changed", "Standing.Rank,from"));
        Assert.Equal("lead", await Part("changed", "Standing.Rank,to"));
        Assert.Equal("member", await Part("added", "Standing.Rank,to"));
        Assert.Equal("lead", await Part("removed", "Standing.Rank,from"));
        Assert.Equal("[personal]", await Part("removed", "Email,from"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit_part where changes::text like '%example.com%'"));
    }

    public static TheoryData<string> Apart() => ["add-apart", "change-apart"];

    [Theory]
    [MemberData(nameof(Apart))]
    public async Task A_member_changed_apart_from_its_team_is_refused(string act)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var version = await VersionAsync(team);
        var added = Guid.CreateVersion7();

        var refused = await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], added), ada, Ct);

        AggregateCases.Answered("apart", refused);
        AggregateCases.Retried("apart", await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], added), ada, Ct));
        Assert.Equal(version, await VersionAsync(team));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where id = $1 or (team_id = $2 and lead)", added, team));
    }

    /// <summary>A read in part, or a member tracked other than as a query read it, is a bug in how the team was loaded: a fresh call would load it the same way.</summary>
    public static TheoryData<string, string> Partial() => new()
    {
        { "filtered", "partial-load" }, { "taken", "partial-load" }, { "loaded-in-part", "partial-load" }, { "remove-partial", "partial-load" },
        { "attached", "attached" }, { "attached-all", "attached" }, { "cleared", "attached" }, { "state-by-hand", "attached" },
    };

    /// <summary>A tracked team doesn't prove its members are all there: each way of holding some of them is refused at its save.</summary>
    [Theory]
    [MemberData(nameof(Partial))]
    public async Task A_team_loaded_without_all_its_members_is_refused_as_it_saves(string act, string answered)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);
        var version = await VersionAsync(team);

        var refused = await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[1], Guid.CreateVersion7()), ada, Ct);

        AggregateCases.Answered(answered, refused);
        // The same call loads it the same way: nothing is gained trying it again.
        AggregateCases.Retried(answered, await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[1], Guid.CreateVersion7()), ada, Ct));
        Assert.Equal(version, await VersionAsync(team));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from team_members where team_id = $1 and not lead", team));
    }

    [Fact]
    public async Task A_team_whose_members_are_loaded_whole_by_hand_saves()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);

        var saved = await dispatcher.SendAsync(new TeamProbe(tenant, team, "loaded-whole", members[1], Guid.CreateVersion7()), ada, Ct);

        Assert.True(saved.IsSuccess, saved.Error?.Message);
        Assert.Equal(3, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    public static TheoryData<string> Moves() => ["move-by-key", "move-by-collection"];

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task A_member_moved_to_another_team_is_refused_before_anything_is_written(string act)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (other, _) = await TeamAsync(dispatcher, tenant, ada, 0);
        var (from, to) = (await VersionAsync(team), await VersionAsync(other));

        var refused = await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], other), ada, Ct);

        AggregateCases.Answered("apart", refused);
        AggregateCases.Retried("apart", await dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], other), ada, Ct));
        Assert.Equal((from, to), (await VersionAsync(team), await VersionAsync(other)));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    public static TheoryData<string, bool> SetBased() => new()
    {
        { "update-members", false }, { "delete-members", false }, { "update-through-projection", false }, { "update-teams", true },
        { "update-team-through-projection", true }, { "set-team-from-member", false },
    };

    [Theory]
    [MemberData(nameof(SetBased))]
    public async Task A_set_based_write_of_a_child_table_is_refused_and_of_a_roots_table_moves_its_version(string act, bool allowed)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 1);
        var version = await VersionAsync(team);

        var sent = await dispatcher.SendAsync(new TeamProbe(tenant, team, act, null, null), ada, Ct);

        if (allowed)
        {
            Assert.True(sent.IsSuccess, sent.Error?.Message);
            Assert.NotEqual(version, await VersionAsync(team));
        }
        else
        {
            Assert.Equal(ErrorKind.Internal, sent.Error!.Kind);
            Assert.Contains(act == "set-team-from-member" ? "sets Team from Member rows of Team's aggregate set-based" : "writes Member rows of Team's aggregate set-based",
                Logged, StringComparison.Ordinal);
            Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1 and not lead", team));
        }
    }

    [Fact]
    public async Task Two_saves_over_the_same_two_teams_in_opposite_orders_take_them_in_one_order()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (first, a) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (second, b) = await TeamAsync(dispatcher, tenant, ada, 1);
        // Every write of a team's row waits a moment holding its lock, so each save has its first team before either reaches its second.
        await postgres.ExecuteAsync("""
            create function team_slowly() returns trigger language plpgsql as $$ begin perform pg_sleep(0.4); return new; end $$;
            create trigger team_slowly before update on teams for each row execute function team_slowly();
            """);
        try
        {
            var both = await Task.WhenAll(
                dispatcher.SendAsync(new TeamProbe(tenant, first, "promote-both", a[0], second, b[0]), ada, Ct),
                dispatcher.SendAsync(new TeamProbe(tenant, second, "promote-both", b[0], first, a[0]), ada, Ct));

            Assert.Single(both, r => r.IsSuccess);
            AggregateCases.Answered("opposite-one-save", Assert.Single(both, r => !r.IsSuccess));
            AggregateCases.Retried("opposite-one-save", both[0].IsSuccess
                ? await dispatcher.SendAsync(new TeamProbe(tenant, second, "promote-both", b[0], first, a[0]), ada, Ct)
                : await dispatcher.SendAsync(new TeamProbe(tenant, first, "promote-both", a[0], second, b[0]), ada, Ct));
        }
        finally
        {
            await postgres.ExecuteAsync("drop trigger team_slowly on teams; drop function team_slowly();");
        }
    }

    [Fact]
    public async Task A_save_interceptor_after_Levees_is_refused_at_start()
    {
        using var host = Build(s => s.ConfigureDbContext<SampleDbContext>(o => o.AddInterceptors(new PromotesAsItSaves())));

        var refused = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext carries PromotesAsItSaves, a save interceptor registered after Levee's", refused?.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_save_interceptor_before_Levees_changes_on_a_member_is_held_to_its_teams_version()
    {
        await CountedAsync();
        using var host = Build(before: o => o.AddInterceptors(new PromotesAsItSaves()));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (version, writes) = (await VersionAsync(team), await WritesAsync(team));
        PromotesAsItSaves.Armed[new TeamId(team)] = true;

        var saved = await dispatcher.SendAsync(new TeamProbe(tenant, team, "load", null, null), ada, Ct);

        Assert.True(saved.IsSuccess, Logged);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where id = $1 and lead", members[0]));
        Assert.NotEqual(version, await VersionAsync(team));
        Assert.Equal(writes + 1, await WritesAsync(team));
    }

    [Fact]
    public async Task A_member_of_another_scope_cant_sit_under_a_team_as_the_apps_role_or_the_owner()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (elsewhere, _) = NewTenant();

        async Task<string?> InsertAsync(string connection, bool scoped)
        {
            await using var db = new NpgsqlConnection(connection);
            await db.OpenAsync(Ct);
            await using var tx = await db.BeginTransactionAsync(Ct);
            await using var insert = new NpgsqlCommand(
                (scoped ? $"select set_config('levee.scope', '{elsewhere}', true); " : "")
                + $"insert into team_members (id, team_id, tenant, email, rank) values ('{Guid.CreateVersion7()}', '{team}', '{elsewhere}', 'x@example.com', 'member')", db, tx);
            try
            {
                await insert.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException refused)
            {
                return refused.SqlState;
            }
        }

        // The app's role in the other scope: the key over the team's id and scope finds no such team.
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await InsertAsync(postgres.App, scoped: true));
        // The owner, past row-level security: the key holds all the same.
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await InsertAsync(postgres.Owner, scoped: false));
        var read = await dispatcher.SendAsync(new GetTeam(team, tenant), ada, Ct);
        Assert.Single(read.Value.Members);
    }

    public static TheoryData<string> ReadEarly() => ["read-then-remove", "read-then-add"];

    /// <summary>
    /// A member read on its own before another operation changed it, then its team loaded whole: EF keeps the instance it
    /// read, so what this operation holds of the member is older than the team it loaded. The member's version, read under
    /// the team's lock, says so: stale, and nothing written, whether the save writes that member or decides over it and adds
    /// another.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadEarly))]
    public async Task A_member_read_before_another_operation_changed_it_is_stale_as_its_team_saves(string act)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);
        // Another lead, so the member promoted below isn't the last one, and removing it decides nothing but whether it's stale.
        Assert.True((await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", members[1], null), ada, Ct)).IsSuccess, Logged);

        var removing = dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], Guid.CreateVersion7()), ada, Ct);
        await Interleave.Read(members[0]).Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var promoted = await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", members[0], null), ada, Ct);
        Interleave.Committed(members[0]).SetResult();
        var removed = await removing;

        Assert.True(promoted.IsSuccess, Logged);
        AggregateCases.Answered("changed-elsewhere", removed);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where id = $1 and lead", members[0]));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit_part where part_id = $1 and change = 'removed'", members[0].ToString()));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
        // The same change, called fresh: it reads the member as the other operation left it.
        if (act == "read-then-remove")
        {
            AggregateCases.Retried("changed-elsewhere", await dispatcher.SendAsync(new RemoveMember(team, tenant, members[0]), ada, Ct));
        }
        else
        {
            AggregateCases.Retried("changed-elsewhere", await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, Guid.CreateVersion7()), ada, Ct));
        }
    }

    /// <summary>
    /// A member read on its own, then removed by another operation that commits, then its team loaded: the team's lock holds
    /// (it was read after the removal), but EF still holds the removed member. That's the aggregate changing under the
    /// operation: stale, and a fresh call succeeds.
    /// </summary>
    [Fact]
    public async Task A_member_another_operation_removed_is_stale_and_a_fresh_call_succeeds()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var added = Guid.CreateVersion7();

        var adding = dispatcher.SendAsync(new TeamProbe(tenant, team, "read-then-add", members[0], added), ada, Ct);
        await Interleave.Read(members[0]).Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var removed = await dispatcher.SendAsync(new RemoveMember(team, tenant, members[0]), ada, Ct);
        Interleave.Committed(members[0]).SetResult();
        var stale = await adding;
        var fresh = await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, added), ada, Ct);

        Assert.True(removed.IsSuccess, Logged);
        AggregateCases.Answered("removed-elsewhere", stale);
        AggregateCases.Retried("removed-elsewhere", fresh);
        Assert.Equal([added], (await dispatcher.SendAsync(new GetTeam(team, tenant), ada, Ct)).Value.Members.Select(m => m.Id));
    }

    public static TheoryData<string> ReadAtAnotherVersion() => ["reload-then-add", "members-then-team"];

    /// <summary>
    /// A member added by another operation while this one holds the team's members as read at an earlier version of the
    /// team (the team reloaded since, or its members read before it): the team's lock holds, but what's held of its members
    /// wasn't read at that version. That's the aggregate changing under the operation: stale, and a fresh call succeeds.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadAtAnotherVersion))]
    public async Task Members_read_at_another_version_of_the_team_are_stale_and_a_fresh_call_succeeds(string act)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var added = Guid.CreateVersion7();

        var adding = dispatcher.SendAsync(new TeamProbe(tenant, team, act, members[0], added), ada, Ct);
        await Interleave.Read(members[0]).Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var theirs = await dispatcher.SendAsync(new AddMember(team, tenant, Guid.CreateVersion7(), "theirs@example.com"), ada, Ct);
        Interleave.Committed(members[0]).SetResult();
        var stale = await adding;
        var fresh = await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, added), ada, Ct);

        Assert.True(theirs.IsSuccess, Logged);
        AggregateCases.Answered("reloaded", stale);
        AggregateCases.Retried("reloaded", fresh);
        Assert.Equal(3, (await dispatcher.SendAsync(new GetTeam(team, tenant), ada, Ct)).Value.Members.Count);
    }

    public static TheoryData<string, bool> RawWrites() => new() { { "insert", true }, { "insert", false }, { "delete", true }, { "delete", false } };

    /// <summary>
    /// Raw SQL against a child table, as the app's own role in the operation's scope, moves no root's version. Committed
    /// before an operation loads the team, it's just what the team loads. Committed after the load and before the save, it's
    /// found under the team's lock: a row the operation never loaded looks, to Levee, exactly like a partial load (internal,
    /// not transient, though a fresh call succeeds), and a row it holds that's gone is the aggregate changing under it (stale).
    /// </summary>
    [Theory]
    [MemberData(nameof(RawWrites))]
    public async Task Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load(string write, bool overlapping)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (raw, added) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var sql = write == "insert"
            ? $"insert into team_members (id, team_id, tenant, email, rank) values ('{raw}', '{team}', '{tenant}', 'raw@example.com', 'member')"
            : $"delete from team_members where id = '{members[0]}'";
        var answered = (write, overlapping) switch
        {
            (_, false) => "raw-before",
            ("insert", true) => "raw-insert-during",
            _ => "raw-delete-during",
        };

        Result<string> saved;
        if (overlapping)
        {
            var adding = dispatcher.SendAsync(new TeamProbe(tenant, team, "load-then-add", raw, added), ada, Ct);
            await Interleave.Read(raw).Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(1, await AsAppAsync(tenant, sql));
            Interleave.Committed(raw).SetResult();
            saved = await adding;
        }
        else
        {
            Assert.Equal(1, await AsAppAsync(tenant, sql));
            saved = await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, added), ada, Ct);
        }

        AggregateCases.Answered(answered, saved);
        if (overlapping)
        {
            Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where id = $1", added));
            AggregateCases.Retried(answered, await dispatcher.SendAsync(new TeamProbe(tenant, team, "add", null, added), ada, Ct));
        }
        Assert.Equal(write == "insert" ? 3 : 1, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    /// <summary>A write of the app's own role, in the scope's own transaction, as raw SQL in an adapter would run: the rows it changed.</summary>
    private async Task<int> AsAppAsync(string tenant, string sql)
    {
        await using var db = new NpgsqlConnection(postgres.App);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", db, tx) { Parameters = { new() { Value = tenant } } })
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var write = new NpgsqlCommand(sql, db, tx);
        var rows = await write.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return rows;
    }

    /// <summary>
    /// Two teams in one save: one loaded whole, its members read before it (which alone commits), the other loaded in part. The
    /// part load is judged on the team it's in, so it's the bug it is, every time, and not a stale answer a retry would loop on.
    /// </summary>
    [Fact]
    public async Task Two_teams_in_one_save_one_loaded_in_part_is_internal_however_often_its_tried()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (whole, _) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (part, members) = await TeamAsync(dispatcher, tenant, ada, 2);
        var versions = (await VersionAsync(whole), await VersionAsync(part));

        var refused = await dispatcher.SendAsync(new TeamProbe(tenant, whole, "two-teams-one-partial", members[1], part), ada, Ct);

        AggregateCases.Answered("two-teams-one-partial", refused);
        AggregateCases.Retried("two-teams-one-partial", await dispatcher.SendAsync(new TeamProbe(tenant, whole, "two-teams-one-partial", members[1], part), ada, Ct));
        Assert.Equal(versions, (await VersionAsync(whole), await VersionAsync(part)));
    }

    [Fact]
    public async Task A_team_removed_whole_keeps_each_member_it_removed_in_its_history()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 2);

        var removed = await dispatcher.SendAsync(new TeamProbe(tenant, team, "remove-whole", null, null), ada, Ct);

        Assert.True(removed.IsSuccess, Logged);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
        Assert.Equal(2, await postgres.CountAsync(
            "select count(*) from levee_audit_part where root_id = $1 and change = 'removed' and part_id = any($2)", team.ToString(), members.Select(m => m.ToString()).ToArray()));
    }

    [Fact]
    public async Task Two_operations_flushing_the_same_two_teams_in_opposite_orders_answer_one_contention_to_try_again()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (first, a) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (second, b) = await TeamAsync(dispatcher, tenant, ada, 1);

        // Each flushes one team, waits until the other has flushed its own, then flushes the other's: each save is in order, the two together aren't.
        var both = await Task.WhenAll(
            dispatcher.SendAsync(new TeamProbe(tenant, first, "flush-each", a[0], second, b[0]), ada, Ct),
            dispatcher.SendAsync(new TeamProbe(tenant, second, "flush-each", b[0], first, a[0]), ada, Ct));

        Assert.Single(both, r => r.IsSuccess);
        AggregateCases.Answered("opposite-flushes", Assert.Single(both, r => !r.IsSuccess));
        AggregateCases.Retried("opposite-flushes", both[0].IsSuccess
            ? await dispatcher.SendAsync(new TeamProbe(tenant, second, "flush-each", b[0], first, a[0]), ada, Ct)
            : await dispatcher.SendAsync(new TeamProbe(tenant, first, "flush-each", a[0], second, b[0]), ada, Ct));
    }

    [Fact]
    public async Task A_save_another_interceptor_suppressed_fails_the_operation()
    {
        using var host = Build(before: o => o.AddInterceptors(new SuppressesWhenArmed()));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 1);
        SuppressesWhenArmed.Armed[new TeamId(team)] = true;

        var refused = await dispatcher.SendAsync(new TeamProbe(tenant, team, "rename", null, null), ada, Ct);

        Assert.Equal(ErrorKind.Internal, refused.Error!.Kind);
        Assert.Contains("suppressed the unit of work's save", Logged, StringComparison.Ordinal);
        Assert.Equal("crew", await postgres.TextAsync("select name from teams where id = $1", team));
    }

    [Fact]
    public async Task The_audit_keeps_what_a_save_wrote_not_what_a_callback_changed_after()
    {
        using var host = Build(before: o => o.AddInterceptors(new DemotesAfterSaving()));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        DemotesAfterSaving.Armed[new TeamId(team)] = true;

        var promoted = await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", members[0], null), ada, Ct);

        Assert.True(promoted.IsSuccess, Logged);
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_audit_part where root_id = $1 and part_id = $2 and change = 'changed' and changes #>> '{Lead,from}' = 'false' "
            + "and changes #>> '{Lead,to}' = 'true' and changes #>> '{Standing.Rank,to}' = 'lead'", team.ToString(), members[0].ToString()));
    }

    public static TheoryData<string, string> Unheld() => new()
    {
        { nameof(UnkeyedCrewsDb), "unkeyed_hands, where Crew's Hands are kept, has no validated key to unkeyed_crews, over columns that can't be null, of Crew's id and its scope (tenant)" },
        { nameof(SharedCrewsDb), "shared_hands, where Crew's Hands are kept, isn't held by the policies shared_crews is" },
        { nameof(NullableCrewsDb), "nullable_hands, where Crew's Hands are kept, has no validated key to nullable_crews, over columns that can't be null" },
        { nameof(UnvalidatedCrewsDb), "unvalidated_hands, where Crew's Hands are kept, has no validated key to unvalidated_crews, over columns that can't be null" },
    };

    [Theory]
    [MemberData(nameof(Unheld))]
    public async Task A_child_table_not_held_to_its_roots_scope_fails_the_hosts_start(string context, string refused)
    {
        var prefix = context.Replace("CrewsDb", "", StringComparison.Ordinal).ToLowerInvariant();
        var (crews, hands) = ($"{prefix}_crews", $"{prefix}_hands");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", crews) == 0)
        {
            var held = context switch
            {
                nameof(UnkeyedCrewsDb) => LeveeSchema.Isolation(hands, "tenant"),
                nameof(SharedCrewsDb) => LeveeSchema.Shared(hands) + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
                // A key Postgres never checked against the rows already there.
                nameof(UnvalidatedCrewsDb) => LeveeSchema.Isolation(hands, "tenant")
                    + $"alter table {crews} add unique (id, tenant); alter table {hands} add foreign key (crew_id, tenant) references {crews} (id, tenant) not valid;",
                _ => LeveeSchema.Isolation(hands, "tenant") + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
            };
            await postgres.ExecuteAsync($"""
                create table {crews} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(crews, "tenant")}
                create table {hands} (id uuid primary key, crew_id uuid not null references {crews} (id) on delete cascade,
                  tenant text {(context == nameof(NullableCrewsDb) ? "" : "not null")});
                {held}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        void Use<TContext>()
            where TContext : DbContext
        {
            builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<TContext>();
        }
        switch (context)
        {
            case nameof(UnkeyedCrewsDb):
                Use<UnkeyedCrewsDb>();
                break;
            case nameof(SharedCrewsDb):
                Use<SharedCrewsDb>();
                break;
            case nameof(NullableCrewsDb):
                Use<NullableCrewsDb>();
                break;
            default:
                Use<UnvalidatedCrewsDb>();
                break;
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains(refused, failure.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", failure.Message, StringComparison.Ordinal);
    }
    /// <summary>
    /// The shape end to end, two firms: each reads and writes its own staff alone, through the pipeline, and a write of a staffer
    /// under the other firm is refused by the database as well as hidden by it.
    /// </summary>
    [Fact]
    public async Task Two_firms_that_are_their_scopes_each_read_and_write_their_own_staff_alone()
    {
        await A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it("firm_id", null);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<FirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Logging.AddProvider(_logs);
        using var host = builder.Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, globex) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (ada, grace) = (new Member($"ada@{acme}", acme.ToString()), new Member($"grace@{globex}", globex.ToString()));
        Assert.True((await dispatcher.SendAsync(new OpenFirm(acme, "Acme"), ada, Ct)).IsSuccess, Logged);
        Assert.True((await dispatcher.SendAsync(new OpenFirm(globex, "Globex"), grace, Ct)).IsSuccess, Logged);

        await dispatcher.SendAsync(new HireStaffer(acme, acme, "one@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(acme, acme, "two@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(globex, globex, "one@globex.example"), grace, Ct);
        var across = await dispatcher.SendAsync(new HireStaffer(globex, acme, "spy@globex.example"), grace, Ct);
        var acmes = await dispatcher.SendAsync(new FirmStaff(acme), ada, Ct);
        var globexes = await dispatcher.SendAsync(new FirmStaff(globex), grace, Ct);

        Assert.Equal("probe.no_firm", across.Error?.Code);
        Assert.Equal(["one@acme.example", "two@acme.example"], acmes.Value);
        Assert.Equal(["one@globex.example"], globexes.Value);
        // Past the pipeline, the app's role in Globex's scope can't put a staffer under Acme, nor see Acme's.
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{globex}', true)", app, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using (var seen = new NpgsqlCommand($"select count(*) from firm_staff where firm_id = '{acme}'", app, tx))
        {
            Assert.Equal(0L, await seen.ExecuteScalarAsync(Ct));
        }
        await using var planted = new NpgsqlCommand($"insert into firm_staff (id, firm_id, email) values (gen_random_uuid(), '{acme}', 'planted@globex.example')", app, tx);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => planted.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    /// <summary>
    /// A root that is its scope (a firm, whose id is the tenant's): its child is isolated on its own key to the root, which is
    /// the root's scope column, so no copy of the scope is kept and the key holds the child to it.
    /// </summary>
    [Theory]
    [InlineData("firm_id", null)]
    [InlineData("id", "own_firm_staff, where Firm's Staff are kept, isn't held by the policies own_firms is")]
    public async Task A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it(string childScope, string? refused)
    {
        var (firms, staff) = refused is null ? ("firms", "firm_staff") : ("own_firms", "own_firm_staff");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", firms) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {firms} (id uuid primary key, name text not null);
                {LeveeSchema.Isolation(firms, "id", "uuid")}
                create table {staff} (id uuid primary key, firm_id uuid not null references {firms} (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation(staff, childScope, "uuid")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        if (refused is null)
        {
            builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<FirmsDb>();
        }
        else
        {
            builder.Services.AddDbContext<OwnFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<OwnFirmsDb>();
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        if (refused is null)
        {
            Assert.Null(failure);
            await host.StopAsync(Ct);
        }
        else
        {
            Assert.Contains(refused, failure?.Message ?? "", StringComparison.Ordinal);
        }
    }
}

/// <summary>An interceptor of the app's own: it promotes every member of an armed team it finds as a save begins.</summary>
internal sealed class PromotesAsItSaves : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var member in eventData.Context!.ChangeTracker.Entries<Sample.Domain.Member>().Where(m => Armed.ContainsKey(m.Entity.TeamId)))
        {
            member.Property(m => m.Lead).CurrentValue = true;
        }
        return ValueTask.FromResult(result);
    }
}

public sealed class Crew : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Hand> Hands { get; private set; } = [];
}

public sealed class Hand
{
    public Guid Id { get; private set; }

    public Guid CrewId { get; private set; }

    public string Tenant { get; private set; } = "";
}

internal abstract class CrewsDb(DbContextOptions options, string crews, string hands) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Crew>(e =>
        {
            e.ToTable(crews);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.HasMany(c => c.Hands).WithOne().HasForeignKey(h => h.CrewId).IsRequired();
        });
        modelBuilder.Entity<Hand>(e =>
        {
            e.ToTable(hands);
            e.Property(h => h.Id).HasColumnName("id");
            e.Property(h => h.CrewId).HasColumnName("crew_id");
            e.Property(h => h.Tenant).HasColumnName("tenant");
        });
    }
}

/// <summary>Its hands isolated as its crews are, but with no key over a crew's id and scope.</summary>
internal sealed class UnkeyedCrewsDb(DbContextOptions<UnkeyedCrewsDb> options) : CrewsDb(options, "unkeyed_crews", "unkeyed_hands");

/// <summary>Its hands keyed to a crew's scope, but shared across scopes where its crews are isolated.</summary>
internal sealed class SharedCrewsDb(DbContextOptions<SharedCrewsDb> options) : CrewsDb(options, "shared_crews", "shared_hands");

/// <summary>Its hands keyed to a crew's scope over a scope column that may be null, which exempts a row from the key.</summary>
internal sealed class NullableCrewsDb(DbContextOptions<NullableCrewsDb> options) : CrewsDb(options, "nullable_crews", "nullable_hands");

/// <summary>Its hands keyed to a crew's scope by a key never validated.</summary>
internal sealed class UnvalidatedCrewsDb(DbContextOptions<UnvalidatedCrewsDb> options) : CrewsDb(options, "unvalidated_crews", "unvalidated_hands");

public sealed class Firm : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";

    public List<Staffer> Staff { get; private set; } = [];

    public static Firm Open(Guid id, string name) => new() { Id = id, Name = name };

    public void Hire(Guid id, string email) => Staff.Add(new Staffer(id, Id, email));
}

public sealed class Staffer(Guid id, Guid firmId, string email)
{
    public Guid Id { get; private set; } = id;

    public Guid FirmId { get; private set; } = firmId;

    public string Email { get; private set; } = email;
}

/// <summary>A firm is its tenant: its id is the scope every operation on it runs in.</summary>
[Operation("probe.firm_open", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record OpenFirm(Guid Firm, string Name) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

/// <summary>Hires into <paramref name="Firm"/>, sent in <paramref name="Scope"/>: another's, where row-level security hides the firm.</summary>
[Operation("probe.firm_hire", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.no_firm"])]
public sealed record HireStaffer(Guid Scope, Guid Firm, string Email) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope.ToString();
}

[Operation("probe.firm_staff", "member", Errors = ["probe.no_firm"])]
public sealed record FirmStaff(Guid Firm) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

public interface IFirms : IRepository<Firm>
{
    void Add(Firm firm);

    Task<Firm?> FindAsync(Guid id, CancellationToken ct);
}

[Adapter]
internal sealed class EfFirms(FirmsDb db) : IFirms
{
    public void Add(Firm firm) => db.Add(firm);

    public Task<Firm?> FindAsync(Guid id, CancellationToken ct) => db.Set<Firm>().SingleOrDefaultAsync(f => f.Id == id, ct);
}

internal sealed class OpenFirmHandler(IFirms firms) : IOperationHandler<OpenFirm, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenFirm operation, OperationContext context, CancellationToken ct)
    {
        firms.Add(Firm.Open(operation.Firm, operation.Name));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class HireStafferHandler(IFirms firms) : IOperationHandler<HireStaffer, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HireStaffer operation, OperationContext context, CancellationToken ct)
    {
        if (await firms.FindAsync(operation.Firm, ct) is not { } firm)
        {
            return Error.NotFound("probe.no_firm", "No such firm here.");
        }
        firm.Hire(context.NewId(), operation.Email);
        return Unit.Value;
    }
}

internal sealed class FirmStaffHandler(IFirms firms) : IOperationHandler<FirmStaff, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(FirmStaff operation, OperationContext context, CancellationToken ct) =>
        await firms.FindAsync(operation.Firm, ct) is { } firm
            ? Result<IReadOnlyList<string>>.Success([.. firm.Staff.Select(s => s.Email).Order(StringComparer.Ordinal)])
            : Error.NotFound("probe.no_firm", "No such firm here.");
}

internal abstract class FirmsBase(DbContextOptions options, string firms, string staff) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Firm>(e =>
        {
            e.ToTable(firms);
            e.Property(f => f.Id).HasColumnName("id");
            e.Property(f => f.Name).HasColumnName("name");
            e.HasMany(f => f.Staff).WithOne().HasForeignKey(s => s.FirmId).IsRequired();
        });
        modelBuilder.Entity<Staffer>(e =>
        {
            e.ToTable(staff);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.FirmId).HasColumnName("firm_id");
            e.Property(s => s.Email).HasColumnName("email");
        });
    }
}

/// <summary>Its staff isolated on their key to the firm, the firm's own scope.</summary>
internal sealed class FirmsDb(DbContextOptions<FirmsDb> options) : FirmsBase(options, "firms", "firm_staff");

/// <summary>Its staff isolated on their own ids, which name no firm.</summary>
internal sealed class OwnFirmsDb(DbContextOptions<OwnFirmsDb> options) : FirmsBase(options, "own_firms", "own_firm_staff");

/// <summary>Two operations taking turns over one member: one has read it, the other has committed.</summary>
internal static class Interleave
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), TaskCompletionSource> Gates = new();

    private static TaskCompletionSource Gate(Guid member, string what) =>
        Gates.GetOrAdd((member, what), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    public static TaskCompletionSource Read(Guid member) => Gate(member, "read");

    public static TaskCompletionSource Committed(Guid member) => Gate(member, "committed");
}

/// <summary>An interceptor of the app's own, before Levee's: it suppresses a save of an armed team.</summary>
internal sealed class SuppressesWhenArmed : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(eventData.Context!.ChangeTracker.Entries<Team>().Any(t => Armed.ContainsKey(t.Entity.Id)) ? InterceptionResult<int>.SuppressWithResult(0) : result);
}

/// <summary>An interceptor of the app's own, before Levee's: once a save of an armed team is written, it demotes its members on the objects.</summary>
internal sealed class DemotesAfterSaving : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        // On the object itself, as the app's code would: the tracker hears nothing until it next looks.
        foreach (var member in eventData.Context!.ChangeTracker.Entries<Sample.Domain.Member>().Where(m => Armed.ContainsKey(m.Entity.TeamId)).ToList())
        {
            typeof(Sample.Domain.Member).GetProperty(nameof(Sample.Domain.Member.Lead))!.SetValue(member.Entity, false);
        }
        return ValueTask.FromResult(result);
    }
}

/// <summary>What a test does to a team, by name: each a way the unit of work holds a team's members to its version, or refuses.</summary>
[Operation("probe.team", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record TeamProbe(string Tenant, Guid Team, string Act, Guid? Member, Guid? Other, Guid? OtherMember = null) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TeamProbeHandler(ITeamProbe teams, IFlush flush, IAggregateHistory history) : IOperationHandler<TeamProbe, string>
{
    public async Task<Result<string>> HandleAsync(TeamProbe operation, OperationContext context, CancellationToken ct)
    {
        var id = new TeamId(operation.Team);
        switch (operation.Act)
        {
            case "promote-held":
            {
                var team = await teams.FindAsync(id, ct);
                await Overlap.MeetAsync(operation.Team, ct);
                team.Promote(operation.Member!.Value);
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                await flush.FlushAsync(ct);
                break;
            }
            case "promote-both":
            {
                var mine = await teams.FindAsync(id, ct);
                var theirs = await teams.FindAsync(new TeamId(operation.Other!.Value), ct);
                // Both calls meet under one key, whichever team each loaded first.
                await Overlap.MeetAsync(operation.Team.CompareTo(operation.Other.Value) < 0 ? operation.Team : operation.Other.Value, ct);
                mine.Promote(operation.Member!.Value);
                theirs.Promote(operation.OtherMember!.Value);
                break;
            }
            case "rename":
                (await teams.FindAsync(id, ct)).Rename("renamed");
                break;
            case "step-down":
                if ((await teams.FindAsync(id, ct)).StepDown(operation.Member!.Value) is { IsSuccess: false } refused)
                {
                    return refused.Error;
                }
                break;
            case "load":
                await teams.FindAsync(id, ct);
                break;
            case "promote":
                (await teams.FindAsync(id, ct)).Promote(operation.Member!.Value);
                await flush.FlushAsync(ct);
                break;
            case "flush-each":
            {
                var mine = await teams.FindAsync(id, ct);
                var theirs = await teams.FindAsync(new TeamId(operation.Other!.Value), ct);
                mine.Promote(operation.Member!.Value);
                await flush.FlushAsync(ct);
                await Overlap.MeetAsync(operation.Team.CompareTo(operation.Other.Value) < 0 ? operation.Team : operation.Other.Value, ct);
                theirs.Promote(operation.OtherMember!.Value);
                await flush.FlushAsync(ct);
                break;
            }
            case "rename-and-add":
            {
                var team = await teams.FindAsync(id, ct);
                team.Rename("renamed");
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                break;
            }
            case "add":
                (await teams.FindAsync(id, ct)).Add(operation.Other!.Value, $"{operation.Other}@example.com");
                break;
            case "add-twice":
            {
                var team = await teams.FindAsync(id, ct);
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                await flush.FlushAsync(ct);
                team.Add(context.NewId(), $"{context.NewId()}@example.com");
                await flush.FlushAsync(ct);
                break;
            }
            case "history":
                return string.Join(",", (await history.OfAsync(id, ct)).Select(c => c.Operation));
            default:
                await teams.ActAsync(operation.Act, id, operation.Member, operation.Other, ct);
                break;
        }
        return "done";
    }
}

/// <summary>Held to the team's version its caller saw, promotes a member; and, when told, adds one to another team too.</summary>
[Operation("probe.team_promote_versioned", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PromoteVersioned(string Tenant, Guid Team, Guid Member, uint Version, Guid? AlsoAddTo = null)
    : IOperation<Unit>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Team);
}

internal sealed class PromoteVersionedHandler(ITeamProbe teams) : IOperationHandler<PromoteVersioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PromoteVersioned operation, OperationContext context, CancellationToken ct)
    {
        (await teams.FindAsync(new TeamId(operation.Team), ct)).Promote(operation.Member);
        if (operation.AlsoAddTo is { } other)
        {
            (await teams.FindAsync(new TeamId(other), ct)).Add(context.NewId(), "also@example.com");
        }
        return Unit.Value;
    }
}

public interface ITeamProbe : IRepository<Team>
{
    Task<Team> FindAsync(TeamId id, CancellationToken ct);

    /// <summary>Reaches the team's members past the team, as a test needs to.</summary>
    Task ActAsync(string act, TeamId team, Guid? member, Guid? other, CancellationToken ct);
}

[Adapter]
internal sealed class EfTeamProbe(SampleDbContext db) : ITeamProbe
{
    public Task<Team> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleAsync(t => t.Id == id, ct);

    private static List<Sample.Domain.Member> MembersOf(Team team) =>
        (List<Sample.Domain.Member>)typeof(Team).GetField("_members", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(team)!;

    public async Task ActAsync(string act, TeamId team, Guid? member, Guid? other, CancellationToken ct)
    {
        switch (act)
        {
            case "add-apart":
                // A team made here, never loaded: only its new member is tracked.
                db.Add(Team.Form(team, (await db.Set<Team>().AsNoTracking().SingleAsync(t => t.Id == team, ct)).Tenant, "crew").Add(other!.Value, "apart@example.com").Value);
                break;
            case "change-apart":
                db.Entry(await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct)).Property(m => m.Lead).CurrentValue = true;
                break;
            case "filtered":
                (await db.Set<Team>().Include(t => t.Members.Where(m => m.Id != member)).SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "x@example.com");
                break;
            case "taken":
                (await db.Set<Team>().Include(t => t.Members.OrderBy(m => m.Id).Take(1)).SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "x@example.com");
                break;
            case "loaded-in-part":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                await db.Entry(found).Collection(t => t.Members).Query().Where(m => m.Id != member).LoadAsync(ct);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "attached":
            {
                // The team without its members, and one member read apart and attached to be changed.
                await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                var apart = await db.Set<Sample.Domain.Member>().AsNoTracking().SingleAsync(m => m.Id == member, ct);
                db.Update(apart);
                break;
            }
            case "attached-all":
            {
                // Every member there, but read apart and attached: what they say they were isn't the store's.
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                foreach (var apart in await db.Set<Sample.Domain.Member>().AsNoTracking().Where(m => m.TeamId == team).ToListAsync(ct))
                {
                    db.Attach(apart);
                    MembersOf(found).Add(apart);
                }
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "cleared":
            {
                // Loaded whole, the tracker cleared, and the same instances attached again.
                var found = await FindAsync(team, ct);
                db.ChangeTracker.Clear();
                db.Attach(found);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "state-by-hand":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                foreach (var apart in await db.Set<Sample.Domain.Member>().AsNoTracking().Where(m => m.TeamId == team).ToListAsync(ct))
                {
                    db.Entry(apart).State = EntityState.Unchanged;
                    MembersOf(found).Add(apart);
                }
                found.Promote(member!.Value);
                break;
            }
            case "read-then-remove":
            {
                await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await FindAsync(team, ct)).Remove(member.Value);
                break;
            }
            case "reload-then-add":
            {
                var found = await FindAsync(team, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                await db.Entry(found).ReloadAsync(ct);
                found.Add(other!.Value, "late@example.com");
                break;
            }
            case "members-then-team":
            {
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ToListAsync(ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "late@example.com");
                break;
            }
            case "two-teams-one-partial":
            {
                // The whole one: its members read before it, then it, renamed.
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ToListAsync(ct);
                (await FindAsync(team, ct)).Rename("renamed");
                // The other without one of its members.
                (await db.Set<Team>().Include(t => t.Members.Where(m => m.Id != member)).SingleAsync(t => t.Id == new TeamId(other!.Value), ct)).Rename("renamed");
                break;
            }
            case "load-then-add":
            {
                var found = await FindAsync(team, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                found.Add(other!.Value, "late@example.com");
                break;
            }
            case "read-then-add":
            {
                await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await FindAsync(team, ct)).Add(other!.Value, "late@example.com");
                break;
            }
            case "remove-partial":
                // Removed without its members loaded: the store's cascade would take rows the save never saw.
                db.Remove(await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct));
                break;
            case "remove-whole":
                db.Remove(await FindAsync(team, ct));
                break;
            case "update-through-projection":
                await db.Set<Team>().Where(t => t.Id == team).SelectMany(t => t.Members, (t, m) => new { t, m })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.m.Lead, true), ct);
                break;
            case "set-team-from-member":
                // A team's own column, set from one member's value: what it decides from that row isn't held to the row's version.
                await db.Set<Team>().Where(t => t.Id == team).Select(t => new { Team = t, Member = t.Members.OrderBy(m => m.Email).First() })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Team.Name, x => x.Member.Email), ct);
                break;
            case "update-team-through-projection":
                // A team's own column, set from what's counted of its members: the setter names the team alone.
                await db.Set<Team>().Where(t => t.Id == team).Select(t => new { Team = t, MemberCount = t.Members.Count })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Team.Name, x => x.MemberCount > 0 ? "occupied" : "empty"), ct);
                break;
            case "loaded-whole":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                await db.Entry(found).Collection(t => t.Members).LoadAsync(ct);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "move-by-key":
            {
                await FindAsync(new TeamId(other!.Value), ct);
                var moving = (await FindAsync(team, ct)).Members.Single(m => m.Id == member);
                db.Entry(moving).Property(m => m.TeamId).CurrentValue = new TeamId(other.Value);
                break;
            }
            case "move-by-collection":
            {
                var to = await FindAsync(new TeamId(other!.Value), ct);
                var from = await FindAsync(team, ct);
                var moving = from.Members.Single(m => m.Id == member);
                MembersOf(from).Remove(moving);
                MembersOf(to).Add(moving);
                break;
            }
            case "update-members":
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ExecuteUpdateAsync(s => s.SetProperty(m => m.Lead, true), ct);
                break;
            case "delete-members":
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ExecuteDeleteAsync(ct);
                break;
            case "update-teams":
                await db.Set<Team>().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, "set-based"), ct);
                break;
            default:
                throw new InvalidOperationException($"No such act: {act}.");
        }
    }
}
