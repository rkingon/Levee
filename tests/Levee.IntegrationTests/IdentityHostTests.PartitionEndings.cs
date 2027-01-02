using System.Net;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A token bound to a partition held to it as it's used once the partition has ended (its tombstone, <c>levee_partition_ended</c>):
/// refused at the Host, at introspection and at its stream's recheck before any refresh, its refresh refused at the token
/// endpoint and from a web's recorded answer, and a member's consent there kept as their record.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The partition ended as its ending leaves it: its members gone, its tombstone written, finished.</summary>
    private static async Task EndPartitionAsync(Database db, string partition) => await OwnerAsync(db, $"""
        begin;
        delete from levee_membership where partition = '{partition}' or partition like '{partition}:%';
        insert into levee_partition_ended (partition, ended_by, finished) values ('{partition}', 'test', true);
        commit;
        """);

    [Fact]
    public async Task A_token_bound_to_a_partition_that_ended_is_refused_at_the_host_at_introspection_and_at_its_streams_recheck()
    {
        var db = await DatabaseAsync();
        var resource = await ResourceServerAsync(db);
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var tokens = await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret"));
        var token = tokens.GetProperty("access_token").GetString()!;
        var person = await UserAsync(app, "jo.partition@example.test", "Correct-horse-88");
        var theirs = await SignInAsync(http, "jo.partition@example.test", "Correct-horse-88");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        Assert.True((await IntrospectAsync(http, resource, "rs-secret", token)).Body.GetProperty("active").GetBoolean());

        var streamed = await StreamedAsync(app, http, tokens, () => EndPartitionAsync(db, "acme"));

        EndedUnauthenticated(streamed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        Inactive(await IntrospectAsync(http, resource, "rs-secret", token));
        // Another partition's ending is nothing to a token bound to none.
        Assert.Equal(HttpStatusCode.OK, await WhoStatusAsync(http, theirs));
        Assert.NotNull(await FindAsync(app, person));
    }

    [Fact]
    public async Task A_delegates_refresh_in_a_partition_that_ended_is_refused_and_the_members_consent_is_kept()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var kit = await UserAsync(app, "kit.partition@example.test", "Correct-horse-89");
        await MemberAsync(db, "acme", kit, "owner");
        var tokens = await ConnectAsync(http, "kit.partition@example.test", "Correct-horse-89");

        await EndPartitionAsync(db, "acme");

        Assert.Equal(HttpStatusCode.Unauthorized, (await McpAsync(http, "tools/list", new { }, tokens.GetProperty("access_token").GetString())).Status);
        var renewed = await RenewAsync(http, tokens);
        Assert.Equal(("invalid_grant", "The partition this token is bound to has ended."), (Error(renewed), renewed.GetProperty("error_description").GetString()));
        var again = await RenewAsync(http, tokens);
        Assert.Equal("invalid_grant", Error(again));
        Assert.Equal(1, await OwnerCountAsync(db, $"""select count(*) from identity."OpenIddictAuthorizations" where "Subject" = '{kit}' and "Status" = 'valid'"""));
    }

    [Fact]
    public async Task A_webs_recorded_refresh_for_a_partition_that_ended_is_never_answered_again()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var api = Client(app);
        var (_, guest) = await WebGuestAsync(api);
        var subject = (await SendAsync(api, "identity.whoami", new { }, guest.GetProperty("access_token").GetString())).Body.GetProperty("subject").GetString()!;
        var session = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData("a guest's browser"u8));
        var first = guest.GetProperty("refresh_token").GetString()!;
        var answered = await RefreshAsync(api, first, session);
        Assert.True(answered.TryGetProperty("access_token", out _), answered.ToString());

        await EndPartitionAsync(db, subject);

        var replayed = await RefreshAsync(api, first, session);
        Assert.Equal(("invalid_grant", "The partition this token is bound to has ended."), (Error(replayed), replayed.GetProperty("error_description").GetString()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, answered.GetProperty("access_token").GetString())).Status);
    }

    [Fact]
    public async Task A_partitions_tombstone_that_cant_be_read_refuses_the_token_never_passes_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, services: s => s.AddScoped<IEndedPartitions, UnreadablePartitions>());
        using var http = Client(app);
        var tokens = await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString())).Status);
        using var scope = app.Services.CreateScope();
        var held = new HeldToken("someone", false, null, null, false, null, false, null, null, null) { Partition = "acme" };
        Assert.Equal(TokenHolds.PartitionUnread, await scope.ServiceProvider.GetRequiredService<TokenHolds>().PartitionRefusedAsync(held, Ct));
    }

    private sealed class UnreadablePartitions : IEndedPartitions
    {
        public Task<bool> EndedAsync(string partition, CancellationToken ct) => throw new NpgsqlException("The server went away.");
    }
}
