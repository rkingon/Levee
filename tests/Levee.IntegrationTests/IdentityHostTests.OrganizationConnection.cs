using System.Net;
using System.Text.Json;
using Levee.Identity;

namespace Levee.IntegrationTests;

/// <summary>
/// A member connects a client once to a whole organization of theirs, where the Host takes it (<c>t.ParentConnections()</c>):
/// offered by name, never chosen for them, and the client then acts in every project under it, their sub-scopes and the
/// organization's own level, each call held to their membership there, its project's parent and their roles as they are then.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static Action<LeveeThirdPartyClients> WholeOrganizations => t => t.Subscopes("live").ParentConnections().ParentNames(org => new NameOrganization(org));

    // The radio a whole organization's choice posts: sealed to the consent, never its key.
    private static string ParentRadio(string page) => Assert.Single(Radios(page), r => r.StartsWith("::", StringComparison.Ordinal));

    private async Task<string> AuthorizationPropertiesAsync(Database db, string subject) =>
        (string)(await OwnerScalarAsync(db, $"select string_agg(\"Properties\", ';') from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{subject}' and \"Status\" = 'valid'"))!;

    private static async Task<string> OrgToolAsync(HttpClient http, string tool, object arguments, string? token)
    {
        var (status, _, body) = await McpAsync(http, "tools/call", Call(tool, arguments), token);
        return status != HttpStatusCode.OK ? status.ToString()
            : body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean()
                ? body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!
                : body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    /// <summary>Signs in, picks the organization as a whole on the consent page, and allows it: the client's tokens.</summary>
    private async Task<(JsonElement Tokens, string Page)> ConnectWholeAsync(HttpClient http, string email, string password, string scope = "integration keys")
    {
        var flow = Start(scope: scope);
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, email, password));
        var page = await PageOfAsync(http, location);
        var whole = await SelectAsync(http, location, page, "Show what it gets there", ParentRadio(page));
        var answered = await AllowAsync(http, whole, ParentRadio(whole));
        var tokens = await ExchangeAsync(http, flow, Returned(answered)["code"]!);
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        return (tokens, whole);
    }

    [Fact]
    public async Task A_member_of_an_organization_alone_connects_to_all_of_it_and_the_client_acts_in_its_projects_and_at_its_level()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var orla = await UserAsync(app, "orla@example.test", "Correct-horse-71");
        await OrganizationsAsync(db, ("acme", "acme-org"), ("rocket", "acme-org"), ("comet", "other-org"));
        await OrgMemberAsync(db, "acme-org", orla, "owner");

        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "orla@example.test", "Correct-horse-71"));
        var page = await PageOfAsync(http, location);
        // Offered by its name beside its projects, never its key, and nothing chosen for the member.
        Assert.Contains("Acme Organization", page, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-org", page, StringComparison.Ordinal);
        Assert.Null(Checked(page));
        var whole = await SelectAsync(http, location, page, "Show what it gets there", ParentRadio(page));
        Assert.StartsWith("::", Checked(whole), StringComparison.Ordinal);
        Assert.Contains("This covers Acme Organization as a whole", whole, StringComparison.Ordinal);
        Assert.Contains("including projects made later", whole, StringComparison.Ordinal);
        Assert.Equal(["integration", "keys"], Granted(whole));
        var tokens = await ExchangeAsync(http, flow, Returned(await AllowAsync(http, whole, ParentRadio(whole)))["code"]!);
        var token = tokens.GetProperty("access_token").GetString();

        // Kept at the organization alone, in a property of its own: never the partition's.
        var kept = await AuthorizationPropertiesAsync(db, orla);
        Assert.Contains("\"levee_parent\":\"acme-org\"", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("levee_scope", kept, StringComparison.Ordinal);
        // Its projects, their sub-scopes, one made after the consent, and the organization's own level.
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme", token));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "rocket", token));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "rocket:live", token));
        await OwnerScalarAsync(db, "select set_config('levee.platform', 'on', false); insert into projects values ('nova', 'acme-org')");
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "nova", token));
        Assert.Equal("\"acme-org\"", await OrgToolAsync(http, "identity_org_read", new { organization = "acme-org" }, token));
        Assert.Equal("[\"acme\",\"nova\",\"rocket\"]", await OrgToolAsync(http, "identity_org_projects", new { organization = "acme-org" }, token));
        Assert.Equal("{}", await OrgToolAsync(http, "identity_org_grant", new { organization = "acme-org", subject = "kit", role = "keyholder" }, token));
        Assert.Equal("{}", await OrgToolAsync(http, "identity_org_invite", new { organization = "acme-org", address = "lia@example.test", role = "keyholder" }, token));
        // Another organization's project, another organization's level, and a role beyond the words consented.
        Assert.Contains("scope.member", await ToolAsync(http, "identity_tenant_read", "comet", token), StringComparison.Ordinal);
        Assert.Contains("scope.parent", await OrgToolAsync(http, "identity_org_read", new { organization = "other-org" }, token), StringComparison.Ordinal);
        Assert.Contains("access.beyond_issuer", await OrgToolAsync(http, "identity_org_grant", new { organization = "acme-org", subject = "kit", role = "owner" }, token),
            StringComparison.Ordinal);
        // Listed at the organization, every tool it may use somewhere in it.
        var listed = await McpAsync(http, "tools/list", new { }, token);
        var tools = listed.Body.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Contains("identity_org_read", tools);
        Assert.Contains("identity_org_projects", tools);
        Assert.Contains("identity_tenant_read", tools);
        Assert.DoesNotContain("identity_whoami", tools);
        // The audit names the member, the client and where.
        Assert.Equal($"{orla}|{ClientId}|acme-org", await OwnerScalarAsync(db,
            "select subject || '|' || client || '|' || parent from levee_audit where operation = 'identity.org_grant'"));

        var renewed = await RenewAsync(http, tokens);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "rocket", renewed.GetProperty("access_token").GetString()));
        var consents = WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct));
        Assert.Contains("across all of Acme Organization", consents, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-org", consents, StringComparison.Ordinal);

        // Revoked on Connected apps: refused at once, its refresh with it.
        var form = Hidden().Matches(consents).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        using (var revoked = await http.PostAsync("Identity/Account/Consents?handler=Revoke", new FormUrlEncodedContent(form), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, revoked.StatusCode);
        }
        Assert.Equal(nameof(HttpStatusCode.Unauthorized), await ToolAsync(http, "identity_tenant_read", "rocket", renewed.GetProperty("access_token").GetString()));
        Assert.Equal("invalid_grant", (await RenewAsync(http, renewed)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_member_of_a_project_and_its_organization_loses_the_whole_connection_with_the_organizations_membership()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var pia = await UserAsync(app, "pia@example.test", "Correct-horse-72");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "acme-org"));
        await OrgMemberAsync(db, "acme-org", pia, "viewer");
        await MemberAsync(db, "rocket", pia, "owner");

        var (tokens, page) = await ConnectWholeAsync(http, "pia@example.test", "Correct-horse-72");
        var token = tokens.GetProperty("access_token").GetString();
        // What the organization's role grants of what was asked, the rest left out, whatever the project's own role grants.
        Assert.Equal(["integration"], Granted(page));
        Assert.Equal(["keys"], Omitted(page));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "rocket", token));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "comet", token));
        // A word the consent lacks that the organization's role doesn't grant: no consent gives it, so no challenge asks for it.
        var (status, _, _) = await McpAsync(http, "tools/call", Call("identity_org_grant", new { organization = "acme-org", subject = "kit", role = "keyholder" }), token);
        Assert.Equal(HttpStatusCode.OK, status);

        await LeaveOrganizationAsync(db, "acme-org", pia);
        Assert.Contains("scope.member", await ToolAsync(http, "identity_tenant_read", "comet", token), StringComparison.Ordinal);
        // The project's own membership never stands in for the organization's.
        Assert.Contains("scope.member", await ToolAsync(http, "identity_tenant_read", "rocket", token), StringComparison.Ordinal);
        Assert.Equal("invalid_grant", (await RenewAsync(http, tokens)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_connection_missing_a_word_the_organizations_role_grants_is_asked_for_it_again()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var ula = await UserAsync(app, "ula@example.test", "Correct-horse-73");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", ula, "owner");

        var (tokens, _) = await ConnectWholeAsync(http, "ula@example.test", "Correct-horse-73", scope: "integration");
        var stepUp = await McpAsync(http, "tools/call", Call("identity_org_grant", new { organization = "acme-org", subject = "kit", role = "keyholder" }),
            tokens.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, stepUp.Status);
        Assert.Contains("insufficient_scope", stepUp.Challenge, StringComparison.Ordinal);
        Assert.Contains("scope=\"integration keys\"", stepUp.Challenge, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_shown_with_the_words_of_its_organization_never_answers_for_the_organization()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var xia = await UserAsync(app, "xia@example.test", "Correct-horse-76");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", xia, "viewer");

        var flow = Start();
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "xia@example.test", "Correct-horse-76"));
        var page = await SelectAsync(http, location, await PageOfAsync(http, location), "Show what it gets there", "rocket");
        Assert.Equal("rocket", Checked(page));
        // The organization grants the very words the project's page showed: allowed from that page, it's the page again, nothing granted.
        using var answered = await AllowAsync(http, page, ParentRadio(page));

        var back = answered.Headers.Location?.OriginalString ?? WebUtility.HtmlDecode(await answered.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(Callback, back, StringComparison.Ordinal);
        Assert.Contains("changed=1", back, StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{xia}' and \"Status\" = 'valid'"));
    }

    [Fact]
    public async Task Organizations_the_page_would_call_by_one_name_are_offered_none_of_them_as_a_whole()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var yan = await UserAsync(app, "yan@example.test", "Correct-horse-77");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "twin-org"));
        await OrgMemberAsync(db, "acme-org", yan, "viewer");
        await OrgMemberAsync(db, "twin-org", yan, "viewer");

        var flow = Start();
        var page = await PageOfAsync(http, ConsentLocation(await SignedInAsync(http, flow.Authorize, "yan@example.test", "Correct-horse-77")));

        Assert.Equal(["comet", "comet:live", "rocket", "rocket:live"], Radios(page).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Radios(page), r => r.StartsWith("::", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_organization_and_a_project_of_the_same_key_are_never_one_consent()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var vic = await UserAsync(app, "vic@example.test", "Correct-horse-74");
        // A project named as the organization is, under another organization the member also belongs to.
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("acme-org", "other-org"));
        await OrgMemberAsync(db, "acme-org", vic, "viewer");
        await OrgMemberAsync(db, "other-org", vic, "viewer");

        var flow = Start();
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "vic@example.test", "Correct-horse-74"));
        var page = await PageOfAsync(http, location);
        var acme = Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "value=\"(::[^\"]+)\"[^>]*/> Acme Organization</label>")).Groups[1].Value;
        var shown = await SelectAsync(http, location, page, "Show what it gets there", "acme-org");
        var project = await ExchangeAsync(http, flow, Returned(await AllowAsync(http, shown, "acme-org"))["code"]!);
        var again = Start();
        var location2 = ConsentLocation(await http.GetAsync(again.Authorize, Ct));
        var page2 = await PageOfAsync(http, location2);
        var whole = await SelectAsync(http, location2, page2, "Show what it gets there",
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(page2, "value=\"(::[^\"]+)\"[^>]*/> Acme Organization</label>")).Groups[1].Value);
        var organization = await ExchangeAsync(http, again, Returned(await AllowAsync(http, whole, Checked(whole)!))["code"]!);

        // Two consents, each of its own kind: the second replaced nothing of the first.
        Assert.Equal(2L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{vic}' and \"Status\" = 'valid'"));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme-org", project.GetProperty("access_token").GetString()));
        // The organization's consent never reads as the project of its key, which is another organization's.
        Assert.Contains("scope.parent", await ToolAsync(http, "identity_tenant_read", "acme-org", organization.GetProperty("access_token").GetString()), StringComparison.Ordinal);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "rocket", organization.GetProperty("access_token").GetString()));
        Assert.StartsWith("::", acme, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_takes_no_whole_organizations_offers_none_and_honors_no_token_issued_for_one()
    {
        var db = await DatabaseAsync();
        await using (var taking = await ThirdPartyHostAsync(db, clients: WholeOrganizations))
        {
            using var http = Connector(taking);
            var wes = await UserAsync(taking, "wes@example.test", "Correct-horse-75");
            await OrganizationsAsync(db, ("rocket", "acme-org"));
            await OrgMemberAsync(db, "acme-org", wes, "viewer");
            var (tokens, _) = await ConnectWholeAsync(http, "wes@example.test", "Correct-horse-75", scope: "integration");

            await using var plain = await ThirdPartyHostAsync(db, clients: t => t.PartitionNames(partition => new NamePartition(partition)));
            using var other = Connector(plain);
            var refused = await McpAsync(other, "tools/call", Call("identity_tenant_read", new { scope = "rocket" }), tokens.GetProperty("access_token").GetString());
            Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
            Assert.Equal("invalid_grant", (await RenewAsync(other, tokens)).GetProperty("error").GetString());

            // Its consent page offers the organization's projects alone; its Connected apps still lists the consent, to revoke it.
            var flow = Start();
            var page = await PageOfAsync(other, ConsentLocation(await SignedInAsync(other, flow.Authorize, "wes@example.test", "Correct-horse-75")));
            Assert.Equal(["rocket"], Radios(page));
            Assert.Contains("across all of", WebUtility.HtmlDecode(await other.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);
        }
    }
}
