using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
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
public sealed partial class ChildRowTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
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
}
