using System.Net;
using System.Text.Json;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// Where a client acts, picked by its member: nothing chosen for them where a whole organization may be offered, the bare
/// partition left out where the app runs no work there, and a client connected to an organization never told or asked its key.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static Action<LeveeThirdPartyClients> ModesAlone => t => t.SubscopesOnly("live", "test").ParentConnections().ParentNames(org => new NameOrganization(org));

    private static async Task<Dictionary<string, JsonElement>> InputsAsync(HttpClient http, string? token) =>
        (await McpAsync(http, "tools/list", new { }, token)).Body.GetProperty("result").GetProperty("tools").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("inputSchema"));

    [Fact]
    public async Task A_client_connected_to_an_organization_finds_its_projects_never_told_the_organizations_key()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var una = await UserAsync(app, "una@example.test", "Correct-horse-81");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "other-org"));
        await OrgMemberAsync(db, "acme-org", una, "owner");
        var (tokens, _) = await ConnectWholeAsync(http, "una@example.test", "Correct-horse-81");
        var token = tokens.GetProperty("access_token").GetString();

        // Not asked for it, and still asked for everything else.
        var inputs = await InputsAsync(http, token);
        Assert.DoesNotContain("organization", inputs["identity_org_projects"].GetRawText(), StringComparison.Ordinal);
        Assert.Equal(["role", "subject"], inputs["identity_org_grant"].GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.True(inputs["identity_tenant_read"].GetProperty("properties").TryGetProperty("scope", out _));

        // What a client that knows only its tools does: the projects, one of them, a write at the organization.
        var projects = JsonDocument.Parse(await OrgToolAsync(http, "identity_org_projects", new { }, token)).RootElement.EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.Equal(["rocket"], projects);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", projects[0], token));
        Assert.Equal("{}", await OrgToolAsync(http, "identity_org_grant", new { subject = "kit", role = "keyholder" }, token));
        Assert.Equal("acme-org", await OwnerScalarAsync(db, "select parent from levee_audit where operation = 'identity.org_grant'"));
        // One that names it still may, and another's is refused, never moved to its own.
        Assert.Equal("\"acme-org\"", await OrgToolAsync(http, "identity_org_read", new { organization = "acme-org" }, token));
        Assert.Contains("scope.parent", await OrgToolAsync(http, "identity_org_grant", new { organization = "other-org", subject = "kit", role = "keyholder" }, token),
            StringComparison.Ordinal);

        // The same server's other callers are asked for it as before.
        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await http.GetAsync(flow.Authorize, Ct));
        var shown = await SelectAsync(http, location, await PageOfAsync(http, location), "Show what it gets there", "rocket");
        var project = await ExchangeAsync(http, flow, Returned(await AllowAsync(http, shown, "rocket"))["code"]!);
        var asked = await InputsAsync(http, project.GetProperty("access_token").GetString());
        Assert.True(asked["identity_org_projects"].GetProperty("properties").TryGetProperty("organization", out _));
    }

    [Fact]
    public async Task Nothing_is_chosen_for_the_member_until_they_pick_and_then_what_they_last_connected()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var zoe = await UserAsync(app, "zoe@example.test", "Correct-horse-82");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", zoe, "owner");

        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "zoe@example.test", "Correct-horse-82"));
        var page = await PageOfAsync(http, location);
        Assert.Null(Checked(page));
        Assert.Contains("Choose where it may act", page, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"allow\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"deny\"", page, StringComparison.Ordinal);
        Assert.Empty(Granted(page));
        Assert.Empty(Omitted(page));
        // Shown with none picked, it's the same page.
        Assert.Null(Checked(await SelectAsync(http, location, page, "Show what it gets there")));

        // Allowed anyway, with a choice or none: nothing granted, the page again at that choice, the consent still waiting.
        foreach (var picked in new[] { "", "rocket:live", ParentRadio(page) })
        {
            using var early = await AllowAsync(http, page, picked);
            Assert.Equal(HttpStatusCode.SeeOther, early.StatusCode);
            Assert.DoesNotContain("changed", early.Headers.Location!.ToString(), StringComparison.Ordinal);
            var again = await PageOfAsync(http, early.Headers.Location!.ToString().TrimStart('/'));
            Assert.Equal(picked is "" ? null : picked[..2], Checked(again)?[..2]);
        }
        var live = await SelectAsync(http, location, page, "Show what it gets there", "rocket:live");
        await ExchangeAsync(http, flow, Returned(await AllowAsync(http, live, "rocket:live"))["code"]!);

        // Connected again: what they chose before is chosen, a project's mode or, once they pick it, the organization.
        var second = Start(scope: "integration keys");
        var next = ConsentLocation(await http.GetAsync(second.Authorize, Ct));
        var reconnect = await PageOfAsync(http, next);
        Assert.Equal("rocket:live", Checked(reconnect));
        Assert.Equal(["integration", "keys"], Granted(reconnect));
        var whole = await SelectAsync(http, next, reconnect, "Show what it gets there", ParentRadio(reconnect));
        await ExchangeAsync(http, second, Returned(await AllowAsync(http, whole, ParentRadio(whole)))["code"]!);
        var third = await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start(scope: "integration keys").Authorize, Ct)));
        Assert.StartsWith("::", Checked(third), StringComparison.Ordinal);
        Assert.Contains("This covers Acme Organization as a whole", third, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_page_that_always_draws_allow_answers_once_it_showed_the_choice()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations, identity: o => o.Pages.Consent<AppConsent>());
        using var http = Connector(app);
        var abe = await UserAsync(app, "abe@example.test", "Correct-horse-83");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", abe, "viewer");

        // Of the words asked, the role grants none: still shown before it's answered, never ended unseen.
        foreach (var (scope, granted) in new[] { ("keys", false), ("integration", true) })
        {
            var flow = Start(scope: scope);
            var asked = !granted ? await SignedInAsync(http, flow.Authorize, "abe@example.test", "Correct-horse-83") : await http.GetAsync(flow.Authorize, Ct);
            var html = await http.GetStringAsync(ConsentLocation(asked), Ct);
            using var early = await SubmitAsync(http, RenderedForm(html, "id", "answer"), Origin, (ConsentState.PartitionField, "rocket:live"), (ConsentState.DecisionField, ConsentState.Allow));
            Assert.Equal(HttpStatusCode.SeeOther, early.StatusCode);
            var again = await http.GetStringAsync(early.Headers.Location!.ToString().TrimStart('/'), Ct);
            Assert.Equal("rocket:live", Partition().Match(again).Groups[1].Value);
            var answer = Returned(await SubmitAsync(http, RenderedForm(again, "id", "answer"), Origin, (ConsentState.PartitionField, "rocket:live"), (ConsentState.DecisionField, ConsentState.Allow)));
            Assert.Equal(granted ? null : "invalid_scope", answer["error"]);
        }
    }

    [Fact]
    public async Task An_app_that_runs_no_work_at_the_partition_itself_offers_its_modes_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.Subscopes("live", "test").ParentConnections().ParentNames(org => new NameOrganization(org)));
        using var client = Connector(app);
        var eli = await UserAsync(app, "eli@example.test", "Correct-horse-84");
        // One connected at a mode, then, more of them than a page looks back over, at partitions themselves.
        var projects = Enumerable.Range(0, 11).Select(i => $"p{i:D2}").Append("rocket").ToList();
        await OrganizationsAsync(db, [.. projects.Select(p => (p, "acme-org"))]);
        await OrgMemberAsync(db, "acme-org", eli, "owner");
        string? bare = null;
        foreach (var key in projects.Prepend("rocket:test"))
        {
            var flow = Start(scope: "integration");
            var at = ConsentLocation(bare is null ? await SignedInAsync(client, flow.Authorize, "eli@example.test", "Correct-horse-84") : await client.GetAsync(flow.Authorize, Ct));
            var picked = await SelectAsync(client, at, await PageOfAsync(client, at), "Show what it gets there", key);
            bare = (await ExchangeAsync(client, flow, Returned(await AllowAsync(client, picked, key))["code"]!)).GetProperty("access_token").GetString();
        }
        Assert.Contains("insufficient_scope", (await McpAsync(client, "tools/call", Call("identity_keys_list", new { scope = "rocket" }), bare)).Challenge, StringComparison.Ordinal);
        app.Services.GetRequiredService<LeveeIdentityOptions>().ThirdParty!.SubscopesOnly("live", "test");

        // The partition is offered to no one, nor by an address naming it, though the client is connected there already.
        var asking = Start(scope: "integration keys");
        var asked = await client.GetAsync(asking.Authorize, Ct);
        var offered = await OfferedAsync(db, asked);
        Assert.Equal(24, offered.Length);
        Assert.All(offered, k => Assert.Contains(':', k));
        var location = ConsentLocation(asked);
        foreach (var page in new[] { await PageOfAsync(client, location), await PageOfAsync(client, location + "&levee_partition=rocket") })
        {
            Assert.All(Radios(page), r => Assert.Contains(':', r));
            Assert.Equal("rocket:test", Checked(page));
        }
        Assert.Equal("access_denied", Returned(await AllowAsync(client, await PageOfAsync(client, location), "rocket"))["error"]);

        // What's connected there holds, and is asked for no word a consent there could no longer give.
        Assert.Equal("ok", await ToolAsync(client, "identity_tenant_read", "rocket", bare));
        Assert.Equal(HttpStatusCode.OK, (await McpAsync(client, "tools/call", Call("identity_keys_list", new { scope = "rocket" }), bare)).Status);

        var again = Start(scope: "integration keys");
        var next = ConsentLocation(await client.GetAsync(again.Authorize, Ct));
        var shown = await SelectAsync(client, next, await PageOfAsync(client, next), "Show what it gets there", "rocket:live");
        var held = await ExchangeAsync(client, again, Returned(await AllowAsync(client, shown, "rocket:live"))["code"]!);
        Assert.Equal("ok", await ToolAsync(client, "identity_tenant_read", "rocket:live", held.GetProperty("access_token").GetString()));
    }

    [Fact]
    public async Task A_project_made_while_the_consent_waits_is_offered_in_its_modes_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: ModesAlone);
        using var http = Connector(app);
        var fin = await UserAsync(app, "fin@example.test", "Correct-horse-85");
        await OrganizationsAsync(db);
        await OrgMemberAsync(db, "acme-org", fin, "owner");
        var location = ConsentLocation(await SignedInAsync(http, Start().Authorize, "fin@example.test", "Correct-horse-85"));
        var page = await PageOfAsync(http, location);
        Assert.Equal(ParentRadio(page), Assert.Single(Radios(page)));
        // Alone on the page, the organization is still the member's to pick.
        Assert.Null(Checked(page));

        await OwnerScalarAsync(db, "select set_config('levee.platform', 'on', false); insert into projects values ('nova', 'acme-org')");

        Assert.Equal(["nova:live", "nova:test"], Radios(await PageOfAsync(http, location)).Where(r => !r.StartsWith("::", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_they_last_connected_is_chosen_past_every_later_one_they_no_longer_reach()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: WholeOrganizations);
        using var http = Connector(app);
        var gil = await UserAsync(app, "gil@example.test", "Correct-horse-86");
        var left = Enumerable.Range(0, 11).Select(i => $"left{i:D2}").ToList();
        foreach (var project in left.Prepend("kept"))
        {
            await MemberAsync(db, project, gil, "viewer");
            var flow = Start(scope: "integration");
            var at = ConsentLocation(project == "kept" ? await SignedInAsync(http, flow.Authorize, "gil@example.test", "Correct-horse-86") : await http.GetAsync(flow.Authorize, Ct));
            var picked = await SelectAsync(http, at, await PageOfAsync(http, at), "Show what it gets there", project);
            Returned(await AllowAsync(http, picked, project));
        }
        var waiting = await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start(scope: "integration").Authorize, Ct)));
        Assert.Equal("left10", Checked(waiting));
        foreach (var project in left)
        {
            await RemoveAsync(db, project, gil);
        }

        Assert.Equal("kept", Checked(await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start(scope: "integration").Authorize, Ct)))));
    }
}
