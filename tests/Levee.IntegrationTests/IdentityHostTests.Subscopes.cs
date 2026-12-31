using System.Net;
using Levee.Identity;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A consent in a partition's sub-scope (<c>acme:live</c>), where the app names its sub-scopes: offered beside the partition,
/// kept as the exact key the member chose, and held there as every delegate is held to its key.
/// </summary>
public sealed partial class IdentityHostTests
{
    // "ok", or what the failed call answered, its code in it.
    private static async Task<string> ToolAsync(HttpClient http, string tool, string scope, string? token)
    {
        var (status, _, body) = await McpAsync(http, "tools/call", Call(tool, new { scope }), token);
        return status != HttpStatusCode.OK ? status.ToString()
            : body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean()
                ? body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!
                : "ok";
    }

    private async Task RoleAsync(Database db, string partition, string subject, string role)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var update = new NpgsqlCommand("update levee_membership set declared_roles = array[$3] where partition = $1 and subject = $2", owner);
        update.Parameters.Add(new() { Value = partition });
        update.Parameters.Add(new() { Value = subject });
        update.Parameters.Add(new() { Value = role });
        Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_member_consents_in_a_subscope_the_app_names_and_the_delegate_acts_at_that_key_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.Subscopes("live", "test").PartitionNames(partition => new NamePartition(partition)));
        using var http = Connector(app);
        var ida = await UserAsync(app, "ida@example.test", "Correct-horse-41");
        await MemberAsync(db, "acme", ida, "owner");

        // Each partition, then each of its sub-scopes, by its partition's name; the exact key is what's posted.
        var flow = Start();
        var asked = await SignedInAsync(http, flow.Authorize, "ida@example.test", "Correct-horse-41");
        var page = WebUtility.HtmlDecode(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct));
        Assert.Equal(["acme", "acme:live", "acme:test"], Partition().Matches(page).Select(m => m.Groups[1].Value));
        Assert.Matches("value=\"acme:live\"[^>]*/> Acme Corporation \\(live\\)</label>", page);
        Assert.Equal(["acme", "acme:live", "acme:test"], await OfferedAsync(db, asked));
        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, asked, partition: "acme:live"))["code"]!);
        var token = tokens.GetProperty("access_token").GetString();

        // At its key alone: neither the partition's own nor its other sub-scope.
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme:live", token));
        Assert.Contains("scope.violation", await ToolAsync(http, "identity_tenant_read", "acme", token), StringComparison.Ordinal);
        Assert.Contains("scope.violation", await ToolAsync(http, "identity_tenant_read", "acme:test", token), StringComparison.Ordinal);
        Assert.Contains("in Acme Corporation (live):", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);

        // Refreshed at that key; a consent in the partition itself is another, beside it.
        var renewed = await RenewAsync(http, tokens);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme:live", renewed.GetProperty("access_token").GetString()));
        var own = Start();
        var ownTokens = await ExchangeAsync(http, own, Returned(await AnswerAsync(http, await http.GetAsync(own.Authorize, Ct), partition: "acme"))["code"]!);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme", ownTokens.GetProperty("access_token").GetString()));
        var kept = await RenewAsync(http, renewed);
        Assert.True(kept.TryGetProperty("access_token", out _), kept.ToString());

        // Consented again at the same key, the one before it goes with its tokens; the partition's own stays.
        var again = Start();
        Returned(await AnswerAsync(http, await http.GetAsync(again.Authorize, Ct), partition: "acme:live"));
        Assert.Equal("invalid_grant", (await RenewAsync(http, kept)).GetProperty("error").GetString());
        Assert.True((await RenewAsync(http, ownTokens)).TryGetProperty("access_token", out _));

        // A sub-scope the app doesn't name is never offered, nor one in a partition the member isn't of.
        foreach (var key in new[] { "acme:prod", "globex:live" })
        {
            var unnamed = Start();
            Assert.Equal("access_denied", Returned(await AnswerAsync(http, await http.GetAsync(unnamed.Authorize, Ct), partition: key))["error"]);
        }

        // Off the partition, Connected apps shows the key, never asking its name.
        await RemoveAsync(db, "acme", ida);
        NamePartitionHandler.Asked.Clear();
        Assert.Contains(" in acme:live:", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);
        Assert.DoesNotContain("acme", NamePartitionHandler.Asked);
    }

    // The keys a consent offers, as its request's row keeps them for whichever replica answers it, read as that replica reads it.
    private static async Task<string[]> OfferedAsync(Database db, HttpResponseMessage asked)
    {
        await using var identity = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);
        await identity.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select partitions from identity.levee_consent_requests where id = $1", identity);
        read.Parameters.Add(new() { Value = Guid.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(new Uri(Origin), asked.Headers.Location!).Query)["id"]!) });
        return (string[])(await read.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_delegate_in_a_subscope_is_held_to_its_members_role_and_membership_as_they_are_now()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.Subscopes("live"));
        using var http = Connector(app);
        var jo = await UserAsync(app, "jo@example.test", "Correct-horse-42");
        await MemberAsync(db, "acme", jo, "owner");
        var flow = Start(scope: "integration keys");
        var tokens = await ExchangeAsync(http, flow,
            Returned(await AnswerAsync(http, await SignedInAsync(http, flow.Authorize, "jo@example.test", "Correct-horse-42"), partition: "acme:live"))["code"]!);
        var token = tokens.GetProperty("access_token").GetString();
        Assert.Equal("ok", await ToolAsync(http, "identity_keys_list", "acme:live", token));

        // Their role there lowered: what it no longer grants is refused at once, whatever the consent said, refreshed or not.
        await RoleAsync(db, "acme", jo, "viewer");
        var refreshed = await RenewAsync(http, tokens);
        foreach (var held in new[] { token, refreshed.GetProperty("access_token").GetString() })
        {
            Assert.Contains("scope.role", await ToolAsync(http, "identity_keys_list", "acme:live", held), StringComparison.Ordinal);
            Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme:live", held));
        }
        tokens = refreshed;

        // No longer a member: refused at once, its refresh refused and its consent gone.
        await RemoveAsync(db, "acme", jo);
        Assert.Contains("scope.member", await ToolAsync(http, "identity_tenant_read", "acme:live", token), StringComparison.Ordinal);
        Assert.Equal("invalid_grant", (await RenewAsync(http, tokens)).GetProperty("error").GetString());
        Assert.DoesNotContain("acme:live", await http.GetStringAsync("Identity/Account/Consents", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delegate_in_a_projects_subscope_holds_by_its_organizations_role_until_neither_membership_does()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.Subscopes("live"));
        using var http = Connector(app);
        var lu = await UserAsync(app, "lu@example.test", "Correct-horse-44");
        await OrganizationOwnerAsync(db, lu);
        await MemberAsync(db, "rocket", lu, "viewer");
        var flow = Start(scope: "integration keys");
        var tokens = await ExchangeAsync(http, flow,
            Returned(await AnswerAsync(http, await SignedInAsync(http, flow.Authorize, "lu@example.test", "Correct-horse-44"), partition: "rocket:live"))["code"]!);
        Assert.Equal("ok", await ToolAsync(http, "identity_keys_list", "rocket:live", tokens.GetProperty("access_token").GetString()));

        // Off the project, the organization's role still grants it there; off both, refused at once and its refresh ends it.
        await RemoveAsync(db, "rocket", lu);
        var renewed = await RenewAsync(http, tokens);
        Assert.Equal("ok", await ToolAsync(http, "identity_keys_list", "rocket:live", renewed.GetProperty("access_token").GetString()));
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var remove = new NpgsqlCommand($"delete from levee_parent_membership where subject = '{lu}'", owner);
            await remove.ExecuteNonQueryAsync(Ct);
        }
        Assert.Contains("scope.member", await ToolAsync(http, "identity_tenant_read", "rocket:live", renewed.GetProperty("access_token").GetString()), StringComparison.Ordinal);
        Assert.Equal("invalid_grant", (await RenewAsync(http, renewed)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_consent_offers_no_subscope_unless_the_app_names_them()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var kit = await UserAsync(app, "kit@example.test", "Correct-horse-43");
        await MemberAsync(db, "acme", kit, "owner");

        var flow = Start();
        var asked = await SignedInAsync(http, flow.Authorize, "kit@example.test", "Correct-horse-43");
        Assert.Equal(["acme"], Partition().Matches(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct)).Select(m => m.Groups[1].Value));
        Assert.Equal("access_denied", Returned(await AnswerAsync(http, asked, partition: "acme:live"))["error"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("live|")]
    [InlineData("live| ")]
    [InlineData("live\r\n")]
    [InlineData("li\0ve")]
    public void A_consents_subscopes_are_named_none_blank_nor_holding_a_control_character(string names)
    {
        string[] named = names.Length == 0 ? [] : names.Split('|');
        var refused = Assert.Throws<ArgumentException>(() => new LeveeIdentityOptions().ThirdPartyClients(t => t.Subscopes(named)));
        Assert.Contains("Fix: t.Subscopes(\"live\", \"test\")", refused.Message, StringComparison.Ordinal);
        var alone = Assert.Throws<ArgumentException>(() => new LeveeIdentityOptions().ThirdPartyClients(t => t.SubscopesOnly(named)));
        Assert.Contains("Fix: t.SubscopesOnly(\"live\", \"test\")", alone.Message, StringComparison.Ordinal);
    }
}
