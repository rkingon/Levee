using Examples.Application;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// The estimate backfill through the Host's own composition and access policy: started by the platform, its pages and each
/// campaign's recompute run as the system job it continues as.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed class EstimateBackfillTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private async Task<object?> OwnerAsync(string sql)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", owner, transaction))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, owner, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    [Fact]
    public async Task A_backfill_recomputes_a_campaign_with_no_estimate_of_this_engine_in_its_own_tenant()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var campaign = Guid.CreateVersion7();
        // A campaign from before estimates: no estimate of any engine yet.
        await OwnerAsync($"""
            insert into campaigns ("Id", "Tenant", "Name", "Rate", "Allowance") values ('{campaign}', '{ada.Tenant}', 'spring launch', 100, 1000)
            """);

        var started = await Dispatcher.SendAsync(new StartEstimateBackfill(), new SystemPrincipal("estimate-backfill"), Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        await Until(async () => (await Dispatcher.SendAsync(new CurrentEstimate(campaign, ada.Tenant), ada, Ct)).IsSuccess);

        var estimate = await Dispatcher.SendAsync(new CurrentEstimate(campaign, ada.Tenant), ada, Ct);
        Assert.Equal(new EstimateView(estimate.Value.Cost, Quick: false, Stale: false), estimate.Value);
        Assert.Equal($"{EstimateEngine.Version}/{EstimateEngine.Policy}", await OwnerAsync(
            $"select engine || '/' || policy from campaign_estimates where campaign_id = '{campaign}' and not quick"));
    }

    [Fact]
    public async Task A_system_job_is_granted_the_backfills_reads_and_publish_and_no_other_members_operation()
    {
        var system = new JobPrincipal("estimate-backfill", System: true);
        var tenant = $"acme-{Guid.NewGuid():N}";

        var read = await Dispatcher.SendAsync(new ReadCampaign(Guid.CreateVersion7(), tenant), system, Ct);
        var revised = await Dispatcher.SendAsync(new ReviseCampaign(Guid.CreateVersion7(), tenant, 100, 1000), system, Ct);

        // Let through, to find no such campaign; refused before anything runs.
        Assert.Equal("campaign.missing", read.Error?.Code);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (revised.Error!.Kind, revised.Error.Code));
    }

    private static async Task Until(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.True(await done());
    }
}
