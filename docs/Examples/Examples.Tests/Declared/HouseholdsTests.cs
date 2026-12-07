using Examples.Application;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A household's forecast: none until one is published, and a household that isn't there missing from every read.</summary>
[Collection(PipelineFixture.Name)]
public sealed class HouseholdsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_household_that_isnt_there_is_missing_from_its_reads_and_its_revision()
    {
        var ada = NewMember();
        var household = Guid.CreateVersion7();

        var read = await Dispatcher.SendAsync(new ReadHousehold(household, ada.Tenant), ada, Ct);
        var forecast = await Dispatcher.SendAsync(new CurrentForecast(household, ada.Tenant), ada, Ct);
        var revised = await Dispatcher.SendAsync(new ReviseHousehold(household, ada.Tenant, 100, 1000), ada, Ct);

        Outcomes.Failed(read, ErrorKind.NotFound, "household.missing");
        Outcomes.Failed(forecast, ErrorKind.NotFound, "household.missing");
        Outcomes.Failed(revised, ErrorKind.NotFound, "household.missing");
    }

    [Fact]
    public async Task A_household_has_no_forecast_until_one_is_published_at_the_version_read()
    {
        var ada = NewMember();
        var household = Guid.CreateVersion7();
        await Owner.RunAsync(pipeline, $"""
            insert into households ("Id", "Tenant", "Name", "MonthlySavings", "Savings", "InputsVersion")
            values ('{household}', '{ada.Tenant}', 'the Lovelaces', 100, 1000, 1)
            """, Ct);

        var none = await Dispatcher.SendAsync(new CurrentForecast(household, ada.Tenant), ada, Ct);
        var read = await Dispatcher.SendAsync(new ReadHousehold(household, ada.Tenant), ada, Ct);
        var published = await Dispatcher.SendAsync(new PublishForecast(household, ada.Tenant, read.Value.Version, read.Value.InputsVersion,
            ForecastEngine.Version, ForecastEngine.Policy, 1234m), ada, Ct);
        var forecast = await Dispatcher.SendAsync(new CurrentForecast(household, ada.Tenant), ada, Ct);

        Outcomes.Failed(none, ErrorKind.NotFound, "forecast.none");
        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.Equal(new ForecastView(1234m, 1, Quick: false, Stale: false), forecast.Value);
    }

    [Fact]
    public async Task A_page_past_the_last_household_queues_nothing_and_is_done()
    {
        var queued = await Dispatcher.SendAsync(new QueueStaleForecasts(Guid.AllBitsSet, ForecastEngine.Version, ForecastEngine.Policy),
            new JobPrincipal("forecast-backfill", System: true), Ct);

        Assert.Equal((0, true), (queued.Value.Queued, queued.Value.Done));
    }
}
