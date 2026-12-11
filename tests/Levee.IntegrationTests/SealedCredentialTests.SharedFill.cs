namespace Levee.IntegrationTests;

/// <summary>A read kept for every tenant, sent with a meter account the platform holds: its own table's, and no tenant's.</summary>
public sealed partial class SealedCredentialTests
{
    private static readonly SystemPrincipal Platform = new("rates");

    private async Task<Guid> ConnectPlatformAsync(Dispatcher dispatcher, PlatformTable table, string key, string? tenant = null)
    {
        var id = Guid.CreateVersion7();
        var connected = await dispatcher.SendAsync(new ConnectPlatformMeter(id, table, "platform-acct", key, tenant), Platform, Ct);
        Assert.True(connected.IsSuccess, connected.Error?.Message);
        return id;
    }

    [Theory]
    [InlineData(SharedRateVia.Platform)]
    [InlineData(SharedRateVia.NestedPlatform)]
    public async Task A_read_kept_for_everyone_is_sent_with_a_credential_the_platform_holds_and_answers_every_caller_from_it(SharedRateVia via)
    {
        var (host, dispatcher, _, _) = await StartAsync();
        using var _ = host;
        var connection = await ConnectPlatformAsync(dispatcher, PlatformTable.Shared, "platform-key");
        var point = $"zip-{Guid.CreateVersion7():N}";
        _wire.Answers(point, 7m);
        if (via == SharedRateVia.NestedPlatform)
        {
            // A platform read reaches beyond what every scope shares, so the fill that sends it keeps nothing, as any read's.
            _wire.Answers(point, 7m);
        }

        var paid = await dispatcher.SendAsync(new ReadSharedRate(point, connection, via), Platform, Ct);
        var saved = await dispatcher.SendAsync(new ReadSharedRate(point, connection, via), new SystemPrincipal("another"), Ct);

        Assert.Equal((7m, 7m), (paid.Value, saved.Value));
        Assert.Equal(via == SharedRateVia.NestedPlatform ? 2 : 1, _wire.Accounts.Count);
        Assert.All(_wire.Accounts, a => Assert.Equal(("platform-acct", "platform-key"), a));
        // Its table's policy is proven after it's locked, which only a statement's own snapshot sees as it is.
        Assert.True(via != SharedRateVia.Platform || ReadSharedRateHandler.Isolation == "read committed");
        Assert.Equal(_wire.Accounts.Count, await postgres.CountAsync("select count(*) from levee_billed_send where connection = $1",
            $"public.{MeterConnectionsDb.PlatformTable}/{connection:D}"));
    }

    /// <summary>
    /// The platform's own OAuth client, sealed on a table only the platform writes, sent under a read kept for everyone through
    /// the pipeline, its token exchanged once: loaded by the fill, the second caller is answered from what it kept; loaded by a
    /// platform read the fill sends, the second caller's is sent again under the same token. A tenant's own client under the
    /// same fill, after the platform's token is held, is still refused.
    /// </summary>
    [Theory]
    [InlineData(SharedRateVia.PlatformClient)]
    [InlineData(SharedRateVia.NestedPlatformClient)]
    public async Task A_read_kept_for_everyone_is_sent_with_the_platforms_own_oauth_client_and_a_tenants_is_still_refused(SharedRateVia via)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var platform = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new ConnectPlatformLedger(platform, "platform-client", "platform-secret"), Platform, Ct)).IsSuccess);
        var tenants = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new ConnectLedger(tenants, tenant, "tenant-client", "tenant-secret"), ada, Ct)).IsSuccess);
        _ledger.Token = _ => Task.FromResult(LedgerWire.Issued("platform-token", 3600));
        _ledger.Api = _ => Task.FromResult(LedgerWire.Json(System.Net.HttpStatusCode.OK, """{"balance":7}"""));
        var point = $"zip-{Guid.CreateVersion7():N}";

        var paid = await dispatcher.SendAsync(new ReadSharedRate(point, platform, via), Platform, Ct);
        var second = await dispatcher.SendAsync(new ReadSharedRate(point, platform, via), new SystemPrincipal("another"), Ct);
        var (exchanges, calls) = (_ledger.Exchanges.Count(), _ledger.Calls.Count());
        var refused = await dispatcher.SendAsync(new ReadSharedRate(point, tenants, SharedRateVia.NestedTenantClient), Platform, Ct);

        Assert.Equal((7m, 7m), (paid.Value, second.Value));
        Assert.Equal($"Basic {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("platform-client:platform-secret"))}",
            Assert.Single(_ledger.Exchanges).Authorization);
        // A platform read reaches beyond what every scope shares, so the fill that sends it keeps nothing, as any read's.
        Assert.Equal(via == SharedRateVia.NestedPlatformClient ? 2 : 1, calls);
        Assert.All(_ledger.Calls, c => Assert.Equal("Bearer platform-token", c.Authorization));
        Assert.Equal(_ledger.Calls.Count(), await postgres.CountAsync("select count(*) from levee_billed_send where connection = $1",
            $"public.{MeterConnectionsDb.PlatformLedgerTable}/{platform:D}"));
        Assert.Equal(LeveeErrors.Internal, refused.Error!.Code);
        Refused("a read kept AcrossScopes");
        Assert.Equal((exchanges, calls), (_ledger.Exchanges.Count(), _ledger.Calls.Count()));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where connection like $1", $"%/{tenants:D}"));
    }

    /// <summary>
    /// A tenant's row a platform read reaches, one on a table only the platform reaches, and one an exchange hands back are no
    /// credential the platform's table proves: each refused before it opens, under the fill however many sends down.
    /// </summary>
    [Theory]
    [InlineData(SharedRateVia.NestedTenant)]
    [InlineData(SharedRateVia.NestedPlatformOnly)]
    [InlineData(SharedRateVia.NestedPartitionReadOnly)]
    [InlineData(SharedRateVia.NestedTenantClient)]
    [InlineData(SharedRateVia.Exchanged)]
    [InlineData(SharedRateVia.NestedExchangedTenant)]
    public async Task A_read_kept_for_everyone_refuses_a_credential_no_platform_table_proves_before_anything_is_sent(SharedRateVia via)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        Guid connection;
        if (via is SharedRateVia.NestedTenant or SharedRateVia.NestedExchangedTenant)
        {
            connection = Guid.CreateVersion7();
            Assert.True((await dispatcher.SendAsync(new ConnectMeter(connection, tenant, "tenant-acct", "tenant-key"), ada, Ct)).IsSuccess);
        }
        else if (via == SharedRateVia.NestedTenantClient)
        {
            connection = Guid.CreateVersion7();
            Assert.True((await dispatcher.SendAsync(new ConnectLedger(connection, tenant, "tenant-client", "tenant-secret"), ada, Ct)).IsSuccess);
        }
        else
        {
            var table = via switch
            {
                SharedRateVia.NestedPlatformOnly => PlatformTable.PlatformOnly,
                SharedRateVia.NestedPartitionReadOnly => PlatformTable.PartitionReadOnly,
                _ => PlatformTable.Shared,
            };
            connection = await ConnectPlatformAsync(dispatcher, table, "platform-key", tenant);
        }
        var exchanged = ReadSharedRateHandler.Exchanged;
        var opened = Keys.Opens;
        var point = $"zip-{Guid.CreateVersion7():N}";

        var refused = await dispatcher.SendAsync(new ReadSharedRate(point, connection, via), Platform, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error!.Code);
        Refused("a read kept AcrossScopes");
        Assert.Empty(_wire.Sent);
        Assert.Empty(_ledger.Sent);
        Assert.Equal(exchanged, ReadSharedRateHandler.Exchanged);
        Assert.Equal(opened, Keys.Opens);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where connection like $1", $"%/{connection:D}"));
        // Nothing was kept: the same read is refused again, never answered from what a refused fill left.
        Assert.Equal(LeveeErrors.Internal, (await dispatcher.SendAsync(new ReadSharedRate(point, connection, via), Platform, Ct)).Error!.Code);
        Assert.Empty(_wire.Sent);
    }
}
