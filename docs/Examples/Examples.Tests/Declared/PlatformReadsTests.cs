using Examples.Contracts;
using Examples.Composition;
using Examples.Kernel;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Declared;

/// <summary>The rest of the catalog: what anyone may read, a member's keys, identity checks and devices, and the platform's own record.</summary>
public sealed class PlatformReadsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task Anyone_reads_a_player_and_the_trial_on_offer()
    {
        var id = Guid.CreateVersion7();

        var player = await Dispatcher.SendAsync(new GetPlayer(id), new AnonymousPrincipal(), Ct);
        var offer = await Dispatcher.SendAsync(new GetTrialOffer(), new AnonymousPrincipal(), Ct);

        Assert.Equal(new PlayerView(id, "Ada"), player.Value);
        Assert.Equal(14, offer.Value.Days);
    }

    [Fact]
    public async Task An_address_joins_the_waitlist_three_times_a_day_whoever_sends_it()
    {
        var address = $"ada.{Guid.NewGuid():N}@example.com";
        Assert.True(EmailAddress.TryParse(address, out var lower));
        Assert.True(EmailAddress.TryParse(address.ToUpperInvariant(), out var upper));
        await InOneQuotaWindowAsync(TimeSpan.FromDays(1));

        for (var i = 0; i < 3; i++)
        {
            Assert.True((await Dispatcher.SendAsync(new JoinWaitlist(lower), new AnonymousPrincipal(), Ct)).IsSuccess);
        }
        var fourth = await Dispatcher.SendAsync(new JoinWaitlist(upper), new AnonymousPrincipal(), Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, fourth.Error?.Code);
    }

    /// <summary>
    /// Returns once the database's clock has at least a minute left in a quota window <paramref name="window"/> long: windows
    /// are cut from the epoch, so calls straddling one's end (a day's, midnight UTC) are counted in two.
    /// </summary>
    private async Task InOneQuotaWindowAsync(TimeSpan window)
    {
        await using var source = NpgsqlDataSource.Create(pipeline.App);
        await using var read = source.CreateCommand("select floor(extract(epoch from clock_timestamp()) * 1000)::int8 % $1");
        read.Parameters.AddWithValue((long)window.TotalMilliseconds);
        TimeSpan left;
        while ((left = window - TimeSpan.FromMilliseconds((long)(await read.ExecuteScalarAsync(Ct))!)) < TimeSpan.FromMinutes(1))
        {
            await Task.Delay(left + TimeSpan.FromMilliseconds(100), Ct);
        }
    }

    [Fact]
    public async Task A_key_is_issued_once_as_a_secret_of_its_own_listed_without_it_and_revoked()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var issued = await Dispatcher.SendAsync(new IssueKey(id, ada.Tenant, "ops@acme.test"), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListKeys(ada.Tenant), ada, Ct);
        var revoked = await Dispatcher.SendAsync(new RevokeKey(id, ada.Tenant), ada, Ct);
        var again = await Dispatcher.SendAsync(new RevokeKey(id, ada.Tenant), ada, Ct);

        Assert.Equal(id, issued.Value.Id);
        Assert.StartsWith("examplesk_", issued.Value.Key, StringComparison.Ordinal);
        var key = Assert.Single(listed.Value);
        Assert.Equal(id, key.Id);
        Assert.Equal(["member"], key.Access);
        Assert.True(revoked.Value);
        Assert.False(again.Value);
    }

    [Fact]
    public async Task An_agents_key_is_issued_for_the_agent_and_the_tenants_own_keys_never_list_it()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var issued = await Dispatcher.SendAsync(new IssueAgentKey(id, ada.Tenant, Guid.CreateVersion7()), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListKeys(ada.Tenant), ada, Ct);

        Assert.Equal(id, issued.Value.Id);
        Assert.StartsWith("examplesk_", issued.Value.Key, StringComparison.Ordinal);
        Assert.Empty(listed.Value);
    }

    [Fact]
    public async Task A_client_is_registered_once_as_a_secret_of_its_own_pending_until_its_first_token_and_revoked()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var registered = await Dispatcher.SendAsync(new RegisterClient(id, ada.Tenant), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListClients(ada.Tenant), ada, Ct);
        var revoked = await Dispatcher.SendAsync(new RevokeClient(id, ada.Tenant), ada, Ct);
        var again = await Dispatcher.SendAsync(new RevokeClient(id, ada.Tenant), ada, Ct);

        Assert.StartsWith("examples_", registered.Value.ClientId, StringComparison.Ordinal);
        var client = Assert.Single(listed.Value);
        Assert.Equal((id, registered.Value.ClientId, true), (client.Id, client.ClientId, client.Pending));
        Assert.True(revoked.Value);
        Assert.False(again.Value);
    }

    [Fact]
    public async Task A_clients_access_is_changed_in_place_never_to_none_and_not_once_its_revoked()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        await Dispatcher.SendAsync(new RegisterClient(id, ada.Tenant), ada, Ct);
        var kept = await Dispatcher.SendAsync(new ChangeClientAccess(id, ada.Tenant, ["member"], []), ada, Ct);
        var emptied = await Dispatcher.SendAsync(new ChangeClientAccess(id, ada.Tenant, [], ["member"]), ada, Ct);
        await Dispatcher.SendAsync(new RevokeClient(id, ada.Tenant), ada, Ct);
        var revoked = await Dispatcher.SendAsync(new ChangeClientAccess(id, ada.Tenant, ["member"], []), ada, Ct);

        Assert.True(kept.Value);
        Assert.Equal(LeveeErrors.InvalidInput, emptied.Error?.Code);
        Assert.False(revoked.Value);
    }

    [Fact]
    public async Task A_vaulted_client_is_let_in_by_its_hand_over_alone_once()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var registered = await Dispatcher.SendAsync(new RegisterVaultedClient(id, ada.Tenant), ada, Ct);
        var handed = await Dispatcher.SendAsync(new HandOverClient(id, ada.Tenant), ada, Ct);
        var again = await Dispatcher.SendAsync(new HandOverClient(id, ada.Tenant), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListClients(ada.Tenant), ada, Ct);

        Assert.StartsWith("examples_", registered.Value.ClientId, StringComparison.Ordinal);
        Assert.True(handed.Value);
        Assert.False(again.Value);
        Assert.True(Assert.Single(listed.Value).Pending);
    }

    [Fact]
    public async Task A_tenants_client_is_admitted_in_its_live_mode_alone()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var signIn = new SystemPrincipal(IdentitySender.Subject);

        var live = await Dispatcher.SendAsync(new AdmitClient($"{tenant}:live"), signIn, Ct);
        var test = await Dispatcher.SendAsync(new AdmitClient($"{tenant}:test"), signIn, Ct);

        Assert.True(live.Value);
        Assert.False(test.Value);
    }

    [Fact]
    public async Task An_identity_check_answers_the_tax_ids_last_four_alone()
    {
        var ada = NewMember();
        Assert.True(TaxId.TryParse("123-45-6789", out var taxId));
        var person = Guid.CreateVersion7();

        var verified = await Dispatcher.SendAsync(new VerifyIdentity(person, ada.Tenant, taxId), ada, Ct);

        Assert.Equal(new IdentityVerified(person, "6789"), verified.Value);
    }

    [Fact]
    public async Task A_serial_no_device_has_is_unknown()
    {
        var ada = NewMember();
        Assert.True(SerialNumber.TryParse("ABC-123456", out var serial));

        var found = await Dispatcher.SendAsync(new FindDevice(ada.Tenant, serial), ada, Ct);

        Outcomes.Failed(found, ErrorKind.NotFound, "devices.unknown");
    }

    [Fact]
    public async Task A_published_document_is_recorded_by_the_platform()
    {
        var recorded = await Dispatcher.SendAsync(new RecordContentPublished($"page-{Guid.NewGuid():N}", "page"), new SystemPrincipal("cms"), Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
    }
}
