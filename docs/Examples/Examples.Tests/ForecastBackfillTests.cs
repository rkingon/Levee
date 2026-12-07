using Examples.Application;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// The forecast backfill through the Host's own composition and access policy: started by the platform, its pages and each
/// household's recompute run as the system job it continues as.
/// </summary>
[Collection(PipelineFixture.Name)]
public sealed class ForecastBackfillTests(PipelineFixture pipeline)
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
    public async Task A_backfill_recomputes_a_household_with_no_forecast_of_this_engine_in_its_own_tenant()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var household = Guid.CreateVersion7();
        // A household from before forecasts: no forecast of any engine yet.
        await OwnerAsync($"""
            insert into households ("Id", "Tenant", "Name", "MonthlySavings", "Savings", "InputsVersion")
            values ('{household}', '{ada.Tenant}', 'the Lovelaces', 100, 1000, 1)
            """);

        var started = await Dispatcher.SendAsync(new StartForecastBackfill(), new SystemPrincipal("forecast-backfill"), Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        await Until(async () => (await Dispatcher.SendAsync(new CurrentForecast(household, ada.Tenant), ada, Ct)).IsSuccess);

        var forecast = await Dispatcher.SendAsync(new CurrentForecast(household, ada.Tenant), ada, Ct);
        Assert.Equal(new ForecastView(forecast.Value.InTenYears, 1, Quick: false, Stale: false), forecast.Value);
        Assert.Equal($"{ForecastEngine.Version}/{ForecastEngine.Policy}", await OwnerAsync(
            $"select engine || '/' || policy from household_forecasts where household_id = '{household}' and not quick"));
    }

    [Fact]
    public async Task A_system_job_is_granted_the_backfills_reads_and_publish_and_no_other_members_operation()
    {
        var system = new JobPrincipal("forecast-backfill", System: true);
        var tenant = $"acme-{Guid.NewGuid():N}";

        var read = await Dispatcher.SendAsync(new ReadHousehold(Guid.CreateVersion7(), tenant), system, Ct);
        var revised = await Dispatcher.SendAsync(new ReviseHousehold(Guid.CreateVersion7(), tenant, 100, 1000), system, Ct);

        // Let through, to find no such household; refused before anything runs.
        Assert.Equal("household.missing", read.Error?.Code);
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
