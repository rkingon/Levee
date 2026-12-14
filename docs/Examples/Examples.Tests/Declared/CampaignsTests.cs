using Examples.Application;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A campaign's estimate: none until one is published, held to the inputs read, and a campaign that isn't there missing from every read.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class CampaignsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_campaign_that_isnt_there_is_missing_from_its_reads_and_its_revision()
    {
        var ada = NewMember();
        var campaign = Guid.CreateVersion7();

        var read = await Dispatcher.SendAsync(new ReadCampaign(campaign, ada.Tenant), ada, Ct);
        var estimate = await Dispatcher.SendAsync(new CurrentEstimate(campaign, ada.Tenant), ada, Ct);
        var revised = await Dispatcher.SendAsync(new ReviseCampaign(campaign, ada.Tenant, 100, 1000), ada, Ct);

        Outcomes.Failed(read, ErrorKind.NotFound, "campaign.missing");
        Outcomes.Failed(estimate, ErrorKind.NotFound, "campaign.missing");
        Outcomes.Failed(revised, ErrorKind.NotFound, "campaign.missing");
    }

    [Fact]
    public async Task A_campaign_has_no_estimate_until_one_is_published_and_a_rename_since_the_read_doesnt_refuse_it()
    {
        var ada = NewMember();
        var campaign = Guid.CreateVersion7();
        await Owner.RunAsync(pipeline, $"""
            insert into campaigns ("Id", "Tenant", "Name", "Rate", "Allowance") values ('{campaign}', '{ada.Tenant}', 'spring launch', 100, 1000)
            """, Ct);

        var none = await Dispatcher.SendAsync(new CurrentEstimate(campaign, ada.Tenant), ada, Ct);
        var read = await Dispatcher.SendAsync(new ReadCampaign(campaign, ada.Tenant), ada, Ct);
        // Its version moves; its inputs don't.
        await Owner.RunAsync(pipeline, $"""update campaigns set "Name" = 'autumn launch' where "Id" = '{campaign}'""", Ct);
        var published = await Dispatcher.SendAsync(new PublishEstimate(campaign, ada.Tenant, read.Value.Version, read.Value.Inputs,
            EstimateEngine.Version, EstimateEngine.Policy, 1234m), ada, Ct);
        var estimate = await Dispatcher.SendAsync(new CurrentEstimate(campaign, ada.Tenant), ada, Ct);

        Outcomes.Failed(none, ErrorKind.NotFound, "estimate.none");
        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.Equal(new EstimateView(1234m, Quick: false, Stale: false), estimate.Value);
    }

    [Fact]
    public async Task A_publish_held_to_inputs_a_revision_moved_is_stale_and_the_revision_answers_its_quick_estimate()
    {
        var ada = NewMember();
        var campaign = Guid.CreateVersion7();
        await Owner.RunAsync(pipeline, $"""
            insert into campaigns ("Id", "Tenant", "Name", "Rate", "Allowance") values ('{campaign}', '{ada.Tenant}', 'spring launch', 100, 1000)
            """, Ct);
        var read = await Dispatcher.SendAsync(new ReadCampaign(campaign, ada.Tenant), ada, Ct);

        var revised = await Dispatcher.SendAsync(new ReviseCampaign(campaign, ada.Tenant, 200, 1000), ada, Ct);
        var published = await Dispatcher.SendAsync(new PublishEstimate(campaign, ada.Tenant, read.Value.Version, read.Value.Inputs,
            EstimateEngine.Version, EstimateEngine.Policy, 1234m), ada, Ct);

        Assert.Equal(new EstimateView(EstimateEngine.Quick(200, 1000), Quick: true, Stale: false), revised.Value);
        Outcomes.Failed(published, ErrorKind.Conflict, LeveeErrors.Stale);
    }

    [Fact]
    public async Task A_page_past_the_last_campaign_queues_nothing_and_is_done()
    {
        var queued = await Dispatcher.SendAsync(new QueueStaleEstimates(Guid.AllBitsSet, EstimateEngine.Version, EstimateEngine.Policy),
            new JobPrincipal("estimate-backfill", System: true), Ct);

        Assert.Equal((0, true), (queued.Value.Queued, queued.Value.Done));
    }
}
