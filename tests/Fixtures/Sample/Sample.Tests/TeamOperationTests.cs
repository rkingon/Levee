using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Sample.Tests;

/// <summary>The teams' operations sent through the dispatcher: a team and its members, written as one aggregate.</summary>
public sealed class TeamOperationTests(SampleDatabase database) : IClassFixture<SampleDatabase>, IAsyncDisposable
{
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private Dispatcher Dispatcher()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Sample:BannedWords"] = "none" }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(database.Postgres.App));
        services.AddDbContext<SampleDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<Dispatcher>();
    }

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_team_formed_gains_and_loses_a_member_and_reads_as_it_stands()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        var grace = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new FormTeam(team, ada.Tenant, "crew"), ada, Ct)).IsSuccess);
        var added = await dispatcher.SendAsync(new AddMember(team, ada.Tenant, grace, "Grace@Example.com"), ada, Ct);
        var removed = await dispatcher.SendAsync(new RemoveMember(team, ada.Tenant, grace), ada, Ct);
        var read = await dispatcher.SendAsync(new GetTeam(team, ada.Tenant), ada, Ct);

        Assert.Equal("grace@example.com", Assert.Single(added.Value.Members).Email);
        Assert.Empty(removed.Value.Members);
        Assert.Equal(("crew", 0), (read.Value.Name, read.Value.Members.Count));
    }

    [Fact]
    public async Task A_team_that_isnt_there_is_missing_to_every_operation_on_it()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var team = Guid.CreateVersion7();

        Outcomes.Failed(await dispatcher.SendAsync(new AddMember(team, ada.Tenant, Guid.CreateVersion7(), "grace@example.com"), ada, Ct), ErrorKind.NotFound, "team.missing");
        Outcomes.Failed(await dispatcher.SendAsync(new RemoveMember(team, ada.Tenant, Guid.CreateVersion7()), ada, Ct), ErrorKind.NotFound, "team.missing");
        Outcomes.Failed(await dispatcher.SendAsync(new GetTeam(team, ada.Tenant), ada, Ct), ErrorKind.NotFound, "team.missing");
    }

    [Fact]
    public async Task An_email_already_on_the_team_is_taken()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new FormTeam(team, ada.Tenant, "crew"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new AddMember(team, ada.Tenant, Guid.CreateVersion7(), "grace@example.com"), ada, Ct)).IsSuccess);

        var again = await dispatcher.SendAsync(new AddMember(team, ada.Tenant, Guid.CreateVersion7(), " GRACE@example.com"), ada, Ct);

        Outcomes.Failed(again, ErrorKind.Conflict, "member.taken");
    }

    [Fact]
    public async Task A_teams_last_lead_isnt_taken_off_it()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var team = Guid.CreateVersion7();
        var grace = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new FormTeam(team, ada.Tenant, "crew"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new AddMember(team, ada.Tenant, grace, "grace@example.com"), ada, Ct)).IsSuccess);
        // No operation of the Sample's makes a lead: the owner does, past row-level security.
        await using (var owner = new NpgsqlConnection(database.Postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var lead = new NpgsqlCommand($"update {SampleDbContext.MembersTable} set lead = true where id = $1", owner) { Parameters = { new() { Value = grace } } };
            await lead.ExecuteNonQueryAsync(Ct);
        }

        var removed = await dispatcher.SendAsync(new RemoveMember(team, ada.Tenant, grace), ada, Ct);

        Outcomes.Failed(removed, ErrorKind.Conflict, "team.lead");
    }
}
