using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A team renamed and its roster published, each held to the version its caller saw.</summary>
public sealed class TeamsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    // No operation forms a team here, so one is seeded; its version is the row's xmin, as the store reads it.
    private async Task<uint> FormAsync(Guid team, string tenant)
    {
        await Owner.RunAsync(pipeline, $"insert into teams (id, tenant, name) values ('{team}', '{tenant}', 'crew')", Ct);
        return Convert.ToUInt32(await Owner.RunAsync(pipeline, $"select xmin::text::bigint from teams where id = '{team}'", Ct),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_team_is_renamed_at_the_version_its_caller_saw_and_one_that_isnt_there_is_missing()
    {
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        var version = await FormAsync(team, ada.Tenant);

        var renamed = await Dispatcher.SendAsync(new RenameTeam(team, ada.Tenant, "squad", version), ada, Ct);
        var missing = await Dispatcher.SendAsync(new RenameTeam(Guid.CreateVersion7(), ada.Tenant, "squad", 1), ada, Ct);

        Assert.Equal(("squad", true), (renamed.Value.Name, renamed.Value.Version != version));
        Outcomes.Failed(missing, ErrorKind.NotFound, "team.missing");
    }

    [Fact]
    public async Task A_teams_history_is_who_renamed_it_and_another_tenant_reads_none()
    {
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        var version = await FormAsync(team, ada.Tenant);
        Assert.True((await Dispatcher.SendAsync(new RenameTeam(team, ada.Tenant, "squad", version), ada, Ct)).IsSuccess);
        var grace = new Member("grace", $"acme-{Guid.NewGuid():N}");

        var history = await Dispatcher.SendAsync(new TeamHistory(team, ada.Tenant), ada, Ct);
        var elsewhere = await Dispatcher.SendAsync(new TeamHistory(team, grace.Tenant), grace, Ct);

        Assert.Equal([("ada", "teams.rename")], history.Value.Select(c => (c.Subject, c.Operation)));
        Assert.Empty(elsewhere.Value);
    }

    [Fact]
    public async Task A_roster_is_written_as_a_note_and_a_team_that_isnt_there_is_missing()
    {
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        var version = await FormAsync(team, ada.Tenant);
        var note = Guid.CreateVersion7();

        var published = await Dispatcher.SendAsync(new PublishRoster(team, ada.Tenant, version, note), ada, Ct);
        var missing = await Dispatcher.SendAsync(new PublishRoster(Guid.CreateVersion7(), ada.Tenant, 1, Guid.CreateVersion7()), ada, Ct);

        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.Equal("crew: 0 members, 0 leading", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
        Outcomes.Failed(missing, ErrorKind.NotFound, "team.missing");
    }
}
