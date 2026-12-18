using System.Net;
using Levee.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>
/// Staff connections rolled out over Hosts of two releases: the install before any Host of 0.18.1, and what an earlier Host
/// still does to a connection a 0.18.1 Host made.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// A Host taking staff connections on a database whose sign-in module 0.18.1's install hasn't reached doesn't start, told to
    /// run it; installed, it starts and its staff connect.
    /// </summary>
    [Fact]
    public async Task A_host_taking_staff_connections_starts_only_on_a_database_the_0_18_1_install_reached()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, "with v as (update levee_module set version = 2 where name = 'identity' returning 1) select count(*) from v");

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StaffConnectorsHostAsync(db));
        await PostgresFixture.ExecuteOnAsync(db.Owner, PostgresFixture.Modules + "\n" + LeveeSchema.Grants("app"));
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-321");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-321", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var look = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);

        Assert.Contains("Levee's module identity", refused.Message, StringComparison.Ordinal);
        Assert.Contains("is version 2", refused.Message, StringComparison.Ordinal);
        Assert.False(Failed(look.Body), look.Body.ToString());
    }

    /// <summary>
    /// A consent an earlier Host revokes (its authorization alone: it knows no connection's standing) ends the connection's
    /// tokens from their next use; what such a revocation can't do is end its standing for a call already spending under it,
    /// which is why every Host runs 0.18.1 before any takes staff connections.
    /// </summary>
    [Fact]
    public async Task A_staff_connection_whose_consent_an_earlier_Host_revoked_is_refused_as_its_token_is_next_used()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-322");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-322", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var connection = await StaffConsentAsync(app, kim, grant);

        var before = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        await OwnerScalarAsync(db, $"""
            with r as (update identity."OpenIddictAuthorizations" set "Status" = 'revoked' where "Id" = '{connection.Consent}' returning 1) select count(*) from r
            """);
        var after = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);

        Assert.False(Failed(before.Body), before.Body.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, after.Status);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_staff_connection where consent = '{connection.Consent}' and revoked_at is null"));
    }
}
