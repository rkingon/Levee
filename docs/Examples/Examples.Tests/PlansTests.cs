using Examples.Composition;
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>A tenant on the default plan until the platform puts it on another: its flags, its limits and its settings follow.</summary>
public sealed class PlansTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private readonly Operator Staff = new($"ops-{Guid.NewGuid():N}");

    /// <summary>The platform's staff member, kept in its operators as the Tool seeds them.</summary>
    private async Task KeptAsync()
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var seed = new NpgsqlCommand($"""
            begin;
            select set_config('levee.platform', 'on', true);
            insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{Staff.Subject}', now());
            commit;
            """, owner);
        await seed.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_tenant_exports_once_the_platform_puts_it_on_pro_and_reads_what_it_set()
    {
        await KeptAsync();
        var tenant = $"acme-{Guid.NewGuid():N}";
        var member = new Member("ada", tenant);

        Assert.Equal(new TenantPlanView("free", false, 30), (await Dispatcher.SendAsync(new TenantPlan(tenant), member, Ct)).Value);
        Assert.Equal(LeveeErrors.FlagOff, (await Dispatcher.SendAsync(new ExportNotes(tenant), member, Ct)).Error!.Code);

        Assert.True((await Dispatcher.SendAsync(new SetTenantPlan(tenant, "pro"), Staff, Ct)).IsSuccess);
        Assert.True((await Dispatcher.SendAsync(new SetRetention(tenant, new Retention(90)), Staff, Ct)).IsSuccess);

        Assert.Equal(new TenantPlanView("pro", true, 90), (await Dispatcher.SendAsync(new TenantPlan(tenant), member, Ct)).Value);
        Assert.Equal("id,title", (await Dispatcher.SendAsync(new ExportNotes(tenant), member, Ct)).Value);
    }

    [Fact]
    public async Task The_platform_turns_a_flag_off_for_one_tenant_whatever_its_plan()
    {
        await KeptAsync();
        var tenant = $"acme-{Guid.NewGuid():N}";
        await Dispatcher.SendAsync(new SetTenantPlan(tenant, "pro"), Staff, Ct);

        Assert.True((await Dispatcher.SendAsync(new SetTenantFlag(tenant, "exports.csv", false), Staff, Ct)).IsSuccess);

        Assert.Equal(LeveeErrors.FlagOff, (await Dispatcher.SendAsync(new ExportNotes(tenant), new Member("ada", tenant), Ct)).Error!.Code);
        Assert.Equal(LeveeErrors.InvalidInput, (await Dispatcher.SendAsync(new SetTenantPlan(tenant, "gold"), Staff, Ct)).Error!.Code);
    }
}
