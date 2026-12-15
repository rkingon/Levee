using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A tenant's own Acme account: connected sealed, and an account that isn't connected unknown to every read of it.</summary>
public sealed class ConnectionsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task An_account_is_connected_with_its_key_sealed()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();

        var connected = await Dispatcher.SendAsync(new ConnectAcme(connection, ada.Tenant, "acct-1", "key-1"), ada, Ct);

        Assert.True(connected.IsSuccess, connected.Error?.Message);
        var held = (string?)await Owner.RunAsync(pipeline, $"select row_to_json(c)::text from tenant_connections c where \"Id\" = '{connection}'", Ct);
        Assert.NotNull(held);
        Assert.DoesNotContain("key-1", held, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_that_isnt_connected_is_unknown_to_its_check_its_price_its_balance_and_its_webhook_key()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();

        var checkedOut = await Dispatcher.SendAsync(new CheckAcmeConnection(connection, ada.Tenant), ada, Ct);
        var price = await Dispatcher.SendAsync(new FindAccountRate(connection, ada.Tenant, "100"), ada, Ct);
        var balance = await Dispatcher.SendAsync(new FindTenantBalance(connection, ada.Tenant, "ledger-1"), ada, Ct);
        var key = await Dispatcher.SendAsync(new RotateAcmeWebhookKey(connection, ada.Tenant, "whsec_a2V5"), ada, Ct);

        Outcomes.Failed(checkedOut, ErrorKind.NotFound, "acme.unknown_connection");
        Outcomes.Failed(price, ErrorKind.NotFound, "acme.unknown_connection");
        Outcomes.Failed(balance, ErrorKind.NotFound, "acme.unknown_connection");
        Outcomes.Failed(key, ErrorKind.NotFound, "acme.unknown_connection");
    }

    [Fact]
    public async Task A_feed_of_an_account_that_isnt_connected_is_unknown_to_its_poll()
    {
        var ada = NewMember();
        var connection = InboundCallers.InScope("acme-statements", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);

        var page = await Dispatcher.SendAsync(new ReadAcmeFeed("statements", null), connection, Ct);

        Outcomes.Failed(page, ErrorKind.NotFound, "acme.unknown_connection");
    }

    [Fact]
    public async Task A_messages_statuses_on_an_account_that_isnt_connected_are_unknown_to_its_poll()
    {
        var ada = NewMember();
        var connection = InboundCallers.InScope("acme-statuses", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);

        var statuses = await Dispatcher.SendAsync(new ReadAcmeStatuses($"msg-{Guid.NewGuid():N}", null), connection, Ct);

        Outcomes.Failed(statuses, ErrorKind.NotFound, "acme.unknown_connection");
    }

    // begin-snippet: webhook-operation-test
    [Fact]
    public async Task An_acme_event_is_kept_as_its_tenants_connection_and_refused_to_a_member()
    {
        var ada = NewMember();
        var connection = InboundCallers.InScope("acme-events", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);
        var note = Guid.CreateVersion7();

        var kept = await Dispatcher.SendAsync(new KeepAcmeEvent(note, "Paid"), connection, Ct);
        var refused = await Dispatcher.SendAsync(new KeepAcmeEvent(Guid.CreateVersion7(), "Paid"), ada, Ct);

        Assert.True(kept.IsSuccess, kept.Error?.Message);
        Assert.Equal("Paid", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
        Assert.Equal(ErrorKind.Forbidden, refused.Error?.Kind);
    }
    // end-snippet

    [Fact]
    public async Task A_sent_messages_status_is_the_latest_acme_numbered_tracked_only_as_its_own_connection()
    {
        var ada = NewMember();
        var connection = InboundCallers.InScope("acme-statuses", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);
        var another = InboundCallers.InScope("acme-statuses", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);
        var acmeId = $"msg-{Guid.NewGuid():N}";
        await Owner.RunAsync(pipeline, $"""
            insert into sent_messages ("Id", "Connection", "Tenant", "AcmeId", "SentAt", "Status", "StatusSequence", "Settled")
            values ('{Guid.CreateVersion7()}', '{connection.Connection}', '{ada.Tenant}', '{acmeId}', now(), 'queued', 0, false)
            """, Ct);

        var failed = await Dispatcher.SendAsync(new TrackAcmeMessage(acmeId, 2, "failed"), connection, Ct);
        var delivered = await Dispatcher.SendAsync(new TrackAcmeMessage(acmeId, 3, "delivered"), connection, Ct);
        var earlier = await Dispatcher.SendAsync(new TrackAcmeMessage(acmeId, 1, "sent"), connection, Ct);
        var anothers = await Dispatcher.SendAsync(new TrackAcmeMessage(acmeId, 4, "failed"), another, Ct);
        var unknown = await Dispatcher.SendAsync(new TrackAcmeMessage($"msg-{Guid.NewGuid():N}", 1, "sent"), connection, Ct);

        Assert.True(failed.IsSuccess, failed.Error?.Message);
        Assert.True(delivered.IsSuccess, delivered.Error?.Message);
        Assert.True(earlier.IsSuccess, earlier.Error?.Message);
        Assert.Equal("delivered|3|True", (string?)await Owner.RunAsync(pipeline,
            $"select \"Status\" || '|' || \"StatusSequence\" || '|' || initcap(\"Settled\"::text) from sent_messages where \"AcmeId\" = '{acmeId}'", Ct));
        Outcomes.Failed(anothers, ErrorKind.NotFound, "acme.unknown_message");
        Outcomes.Failed(unknown, ErrorKind.NotFound, "acme.unknown_message");
    }

    [Fact]
    public async Task An_acme_payment_is_kept_in_any_mode_of_its_tenant_and_refused_in_another_tenant()
    {
        var ada = NewMember();
        var connection = InboundCallers.InScope("acme-payments", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);

        var live = await Dispatcher.SendAsync(new KeepAcmePayment(WorkScope.Partitioned(ada.Tenant, "live"), Guid.CreateVersion7(), 12m), connection, Ct);
        var test = await Dispatcher.SendAsync(new KeepAcmePayment(WorkScope.Partitioned(ada.Tenant, "test"), Guid.CreateVersion7(), 12m), connection, Ct);
        var elsewhere = await Dispatcher.SendAsync(new KeepAcmePayment(WorkScope.Partitioned(NewMember().Tenant, "live"), Guid.CreateVersion7(), 12m), connection, Ct);

        Assert.True(live.IsSuccess, live.Error?.Message);
        Assert.True(test.IsSuccess, test.Error?.Message);
        Assert.Equal(ErrorKind.Forbidden, elsewhere.Error?.Kind);
    }
}
