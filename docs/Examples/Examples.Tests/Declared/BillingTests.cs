using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>Bills issued once, subscriptions renewed a period at a time, and what a month's billed quotes and assistant usage are.</summary>
public sealed class BillingTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    private Task<object?> IssuedAtAsync(Guid bill) => Owner.RunAsync(pipeline, $"select \"IssuedAt\" from bills where \"Id\" = '{bill}'", Ct);

    private Task<object?> OpenBillAsync(Guid bill, string tenant) => Owner.RunAsync(pipeline,
        $"insert into bills (\"Id\", \"Tenant\", \"DueAt\") values ('{bill}', '{tenant}', now() - interval '1 day')", Ct);

    [Fact]
    public async Task A_bill_is_issued_once()
    {
        var ada = NewMember();
        var bill = Guid.CreateVersion7();
        await OpenBillAsync(bill, ada.Tenant);

        var issued = await Dispatcher.SendAsync(new IssueBill(ada.Tenant, bill), ada, Ct);
        var first = await IssuedAtAsync(bill);
        var again = await Dispatcher.SendAsync(new IssueBill(ada.Tenant, bill), ada, Ct);

        Assert.True(issued.IsSuccess && again.IsSuccess);
        Assert.IsType<DateTime>(first);
        Assert.Equal(first, await IssuedAtAsync(bill));
    }

    [Fact]
    public async Task A_due_bill_is_queued_to_be_issued()
    {
        var ada = NewMember();
        var bill = Guid.CreateVersion7();
        await OpenBillAsync(bill, ada.Tenant);

        var queued = await Dispatcher.SendAsync(new IssueDueBills(ada.Tenant), ada, Ct);

        Assert.Equal(1, queued.Value);
    }

    [Fact]
    public async Task A_subscription_renews_only_its_next_period_and_one_that_isnt_there_is_unknown()
    {
        var ada = NewMember();
        var subscription = Guid.CreateVersion7();
        await Owner.RunAsync(pipeline, $"""
            insert into subscriptions ("Id", "Tenant", "Monthly", "PaidThrough") values ('{subscription}', '{ada.Tenant}', 30, '2026-11-01')
            """, Ct);

        var paid = await Dispatcher.SendAsync(new RenewSubscription(subscription, ada.Tenant, "2026-10"), ada, Ct);
        var ahead = await Dispatcher.SendAsync(new RenewSubscription(subscription, ada.Tenant, "2027-01"), ada, Ct);
        var unknown = await Dispatcher.SendAsync(new RenewSubscription(Guid.CreateVersion7(), ada.Tenant, "2026-11"), ada, Ct);

        // A period already paid is renewed as nothing, so it queues no charge.
        Assert.True(paid.IsSuccess, paid.Error?.Message);
        Outcomes.Failed(ahead, ErrorKind.Validation, "subscriptions.period_ahead");
        Outcomes.Failed(unknown, ErrorKind.NotFound, "subscriptions.unknown");
    }

    [Fact]
    public async Task A_charge_runs_only_in_its_callers_scope()
    {
        var ada = NewMember();

        var charged = await Dispatcher.SendAsync(new ChargeSubscription(Guid.CreateVersion7(), 30m, "sub-1:2026-11"), ada, Ct);

        // Refused before its handler, so nothing reaches the payment vendor.
        Outcomes.Failed(charged, ErrorKind.Forbidden, "scope.caller");
    }

    [Fact]
    public async Task A_months_billed_quotes_are_read_and_a_month_written_otherwise_is_refused()
    {
        var ada = NewMember();

        var billed = await Dispatcher.SendAsync(new BilledQuotes(ada.Tenant, "2026-11"), ada, Ct);
        var refused = await Dispatcher.SendAsync(new BilledQuotes(ada.Tenant, "November"), ada, Ct);

        Assert.Empty(billed.Value);
        Outcomes.Failed(refused, ErrorKind.Validation, "quotes.month");
    }

    [Fact]
    public async Task A_months_assistant_usage_is_its_tenants_lines_and_a_month_not_written_so_is_refused()
    {
        var ada = NewMember();

        var used = await Dispatcher.SendAsync(new AssistantUsage(ada.Tenant, "2026-11"), ada, Ct);
        var refused = await Dispatcher.SendAsync(new AssistantUsage(ada.Tenant, "November"), ada, Ct);

        Assert.Empty(used.Value);
        Outcomes.Failed(refused, ErrorKind.Validation, "assistant.month");
    }
}
