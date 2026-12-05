using Levee.EntityFrameworkCore;
using Levee.Cases;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A write held to the version of a root it only read (<see cref="IReadVersionedOperation{TId}"/>), as the app's
/// least-privilege role runs it: the sample's team read, a note of its roster written.
/// </summary>
public sealed class ReadVersionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private IHost Build(Action<DbContextOptionsBuilder>? before = null, bool works = false)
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
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (works)
                {
                    o.Queues["rosters"] = new QueueOptions { MaxWorkers = 1 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<TeamView> TeamAsync(Dispatcher dispatcher, string tenant, Member caller)
    {
        var team = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new FormTeam(team, tenant, "crew"), caller, Ct)).IsSuccess);
        var added = await dispatcher.SendAsync(new AddMember(team, tenant, Guid.CreateVersion7(), "grace@example.com"), caller, Ct);
        Assert.True(added.IsSuccess, added.Error?.Message);
        return added.Value;
    }

    /// <summary>A write of the team's: a member added, which moves its version.</summary>
    private static async Task<TeamView> MoveAsync(Dispatcher dispatcher, string tenant, Member caller, Guid team)
    {
        var added = await dispatcher.SendAsync(new AddMember(team, tenant, Guid.CreateVersion7(), $"{Guid.CreateVersion7():N}@example.com"), caller, Ct);
        Assert.True(added.IsSuccess, added.Error?.Message);
        return added.Value;
    }

    private Task<long> NotesAsync(Guid note) => postgres.CountAsync("select count(*) from notes where id = $1", note);

    [Fact]
    public async Task A_write_held_to_the_team_it_read_commits_while_the_team_is_where_it_read_it()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        var note = Guid.CreateVersion7();

        var published = await dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note), ada, Ct);

        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.Equal("crew: 1", await postgres.TextAsync("select text from notes where id = $1", note));
    }

    [Fact]
    public async Task A_write_held_to_the_team_it_read_is_stale_when_the_team_moved_before_it_commits()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        var note = Guid.CreateVersion7();

        // It reads the team at the version it names, then another write of the team commits before it does.
        var publishing = dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note, RosterAct.WaitAfterRead), ada, Ct);
        await Rosters.Read(note).Task.WaitAsync(Wait, Ct);
        var moved = await MoveAsync(dispatcher, tenant, ada, team.Id);
        Rosters.Go(note).SetResult();
        var refused = await publishing;

        AggregateCases.Answered("read-moved", refused);
        Assert.Equal(0, await NotesAsync(note));
        // A fresh call reads the team again, at the version it's at now.
        AggregateCases.Retried("read-moved", await dispatcher.SendAsync(new PublishRoster(tenant, team.Id, moved.Version, note), ada, Ct));
        Assert.Equal("crew: 2", await postgres.TextAsync("select text from notes where id = $1", note));
    }

    [Fact]
    public async Task A_write_held_to_a_team_that_moved_is_refused_as_the_team_loads()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        await MoveAsync(dispatcher, tenant, ada, team.Id);
        var note = Guid.CreateVersion7();

        var refused = await dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note), ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale, false), (refused.Error!.Kind, refused.Error.Code, refused.Error.Transient));
        // Refused by the load itself: the handler never went on from it.
        Assert.False(Rosters.Acted.ContainsKey(note));
        Assert.Equal(0, await NotesAsync(note));
    }

    [Fact]
    public async Task A_write_held_to_a_team_deleted_before_it_commits_is_stale()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        var note = Guid.CreateVersion7();

        var publishing = dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note, RosterAct.WaitAfterRead), ada, Ct);
        await Rosters.Read(note).Task.WaitAsync(Wait, Ct);
        await postgres.ExecuteAsync($"delete from teams where id = '{team.Id}'");
        Rosters.Go(note).SetResult();
        var refused = await publishing;

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), (refused.Error!.Kind, refused.Error.Code));
        Assert.Equal(0, await NotesAsync(note));
    }

    [Fact]
    public async Task A_write_held_to_another_scopes_team_is_stale_and_says_no_more()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (theirs, grace) = NewTenant();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, theirs, grace);
        var mine = await TeamAsync(dispatcher, tenant, ada);
        var moved = Guid.CreateVersion7();
        var stale = dispatcher.SendAsync(new PublishRoster(tenant, mine.Id, mine.Version, moved, RosterAct.WaitAfterRead), ada, Ct);
        await Rosters.Read(moved).Task.WaitAsync(Wait, Ct);
        await MoveAsync(dispatcher, tenant, ada, mine.Id);
        Rosters.Go(moved).SetResult();
        var note = Guid.CreateVersion7();

        // Its true version, named from another tenant: the commit finds no row it may see.
        var refused = await dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note, RosterAct.Blind), ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), (refused.Error!.Kind, refused.Error.Code));
        // Answered as a team that moved is: whether it's there, in another scope, isn't told.
        Assert.Equal((await stale).Error!.Message, refused.Error.Message);
        Assert.Equal(0, await NotesAsync(note));
    }

    [Fact]
    public async Task One_operation_edits_a_team_held_to_its_version_and_is_held_to_another_it_read()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (edited, read) = (await TeamAsync(dispatcher, tenant, ada), await TeamAsync(dispatcher, tenant, ada));

        var renamed = await dispatcher.SendAsync(new RenameReading(tenant, edited.Id, edited.Version, read.Id, read.Version, "first"), ada, Ct);
        var now = (await dispatcher.SendAsync(new GetTeam(edited.Id, tenant), ada, Ct)).Value;
        var readMoved = await MoveAsync(dispatcher, tenant, ada, read.Id);
        var staleRead = await dispatcher.SendAsync(new RenameReading(tenant, edited.Id, now.Version, read.Id, read.Version, "second"), ada, Ct);
        var staleEdit = await dispatcher.SendAsync(new RenameReading(tenant, edited.Id, edited.Version, read.Id, readMoved.Version, "third"), ada, Ct);
        var current = await dispatcher.SendAsync(new RenameReading(tenant, edited.Id, now.Version, read.Id, readMoved.Version, "fourth"), ada, Ct);

        Assert.True(renamed.IsSuccess, renamed.Error?.Message);
        Assert.Equal(LeveeErrors.Stale, staleRead.Error?.Code);
        Assert.Equal(LeveeErrors.Stale, staleEdit.Error?.Code);
        Assert.True(current.IsSuccess, current.Error?.Message);
        Assert.Equal("fourth after crew", await postgres.TextAsync("select name from teams where id = $1", edited.Id));
        Assert.Equal("crew", await postgres.TextAsync("select name from teams where id = $1", read.Id));
    }

    [Fact]
    public async Task The_team_read_is_held_for_share_so_a_writer_of_it_waits_for_the_commit()
    {
        using var host = Build(before: o => o.AddInterceptors(new PausesBeforeTheAudit()));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        var note = Guid.CreateVersion7();
        var (reached, go) = PausesBeforeTheAudit.Arm(note);

        // Paused after its commit compared the team's version, before COMMIT.
        var publishing = dispatcher.SendAsync(new PublishRoster(tenant, team.Id, team.Version, note), ada, Ct);
        await reached.Task.WaitAsync(Wait, Ct);
        var moving = MoveAsync(dispatcher, tenant, ada, team.Id);
        var first = await Task.WhenAny(moving, Task.Delay(TimeSpan.FromSeconds(1), Ct));
        go.SetResult();

        Assert.NotSame(moving, first);
        Assert.True((await publishing).IsSuccess);
        await moving;
        Assert.Equal(1, await NotesAsync(note));
    }

    [Fact]
    public async Task Two_writes_each_editing_the_team_the_other_read_answer_one_contention_to_try_again()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (a, b) = (await TeamAsync(dispatcher, tenant, ada), await TeamAsync(dispatcher, tenant, ada));

        // Each locks its own team as it flushes, then takes the other's for share as it commits: a cycle the store breaks.
        var both = await Task.WhenAll(
            dispatcher.SendAsync(new RenameReading(tenant, a.Id, a.Version, b.Id, b.Version, "a", Meet: true), ada, Ct),
            dispatcher.SendAsync(new RenameReading(tenant, b.Id, b.Version, a.Id, a.Version, "b", Meet: true), ada, Ct));

        Assert.Single(both, r => r.IsSuccess);
        var refused = Assert.Single(both, r => !r.IsSuccess).Error!;
        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.Contention, true), (refused.Kind, refused.Code, refused.Transient));
    }

    [Fact]
    public async Task A_job_holding_a_stale_read_is_cancelled_and_writes_nothing()
    {
        using var host = Build(works: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = await TeamAsync(dispatcher, tenant, ada);
        var note = Guid.CreateVersion7();

        // Queued at the version read, and the team moved before a worker takes it: a newer recompute is the one that counts.
        var queued = await dispatcher.SendAsync(new QueueRoster(tenant, team.Id, team.Version, note), ada, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Message);
        await MoveAsync(dispatcher, tenant, ada, team.Id);
        await host.StartAsync(Ct);
        var state = "";
        await StepHosts.EventuallyAsync(async () => (state = await postgres.TextAsync(
            "select coalesce(max(state::text), '') from oxbow_job where id = $1 and state in ('completed', 'cancelled', 'discarded')", queued.Value)) != "");
        await host.StopAsync(Ct);

        Assert.Equal("cancelled", state);
        Assert.Contains(LeveeErrors.Stale, await postgres.TextAsync("select coalesce(errors[array_upper(errors, 1)] ->> 'error', '') from oxbow_job where id = $1", queued.Value),
            StringComparison.Ordinal);
        Assert.Equal(0, await NotesAsync(note));
    }

    [Fact]
    public async Task A_write_held_to_a_root_its_id_keys_none_of_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<YardsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<YardsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("PublishRoster names the root it read by a TeamId, but no aggregate root in YardsDb is keyed by one, so there's no root to hold to the version it read",
            failure?.Message, StringComparison.Ordinal);
    }
}
