using System.Net;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A member's consent page offers the partitions they reach through their organization's membership beside their own, a page
/// at a time, and shows what the client would be granted at the one chosen and what their roles there leave out: the answer
/// grants exactly that, read again as it's posted.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static string ConsentLocation(HttpResponseMessage asked)
    {
        Assert.True(asked.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther, asked.StatusCode.ToString());
        return asked.Headers.Location!.ToString().TrimStart('/');
    }

    private static async Task<string> PageOfAsync(HttpClient http, string location) => WebUtility.HtmlDecode(await http.GetStringAsync(location, Ct));

    private static List<string> Radios(string page) => [.. Partition().Matches(page).Select(m => m.Groups[1].Value)];

    // The radio checked, whose words the page shows.
    private static string? Checked(string page) =>
        System.Text.RegularExpressions.Regex.Match(page, "name=\"levee_partition\" value=\"([^\"]+)\" checked=\"checked\"") is { Success: true } m ? m.Groups[1].Value : null;

    private const string OmittedMarker = "class=\"consent-group consent-omitted\"";

    private static List<string> Granted(string page)
    {
        var start = page.IndexOf("it would be allowed to:", StringComparison.Ordinal);
        if (start < 0)
        {
            return [];
        }
        var end = page.IndexOf(OmittedMarker, start, StringComparison.Ordinal) is >= 0 and var omitted ? omitted : page.IndexOf("class=\"consent-actions\"", start, StringComparison.Ordinal);
        return Codes(page[start..end]);
    }

    private static List<string> Omitted(string page) =>
        page.IndexOf(OmittedMarker, StringComparison.Ordinal) is >= 0 and var start ? Codes(page[start..page.IndexOf("class=\"consent-actions\"", start, StringComparison.Ordinal)]) : [];

    private static List<string> Codes(string part) => [.. System.Text.RegularExpressions.Regex.Matches(part, "<code>([^<]+)</code>").Select(m => m.Groups[1].Value)];

    // The page's form posted to the page itself with one selection: the radio chosen, or the next page.
    private static async Task<string> SelectAsync(HttpClient http, string location, string page, string button, string? partition = null)
    {
        var form = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        var target = System.Text.RegularExpressions.Regex.Match(page, $"formaction=\"([^\"]+)\" name=\"levee_select\" value=\"([^\"]*)\">{button}</button>");
        Assert.True(target.Success, $"No '{button}' on the page.");
        form["levee_select"] = WebUtility.HtmlDecode(target.Groups[2].Value);
        if ((partition ?? Checked(page)) is { } chosen)
        {
            form["levee_partition"] = chosen;
        }
        using var response = await http.PostAsync(WebUtility.HtmlDecode(target.Groups[1].Value).TrimStart('/'), new FormUrlEncodedContent(form), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
    }

    // The access words a token response grants, as its scope names them beside the protocol's.
    // Allow, from the page as it's shown, at one of its partitions.
    private static Task<HttpResponseMessage> AllowAsync(HttpClient http, string page, string partition)
    {
        var form = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        form["levee_decision"] = "allow";
        form["levee_partition"] = partition;
        return http.PostAsync("connect/authorize", new FormUrlEncodedContent(form), Ct);
    }

    private static string[] WordsOf(JsonElement tokens) =>
        [.. tokens.GetProperty("scope").GetString()!.Split(' ').Where(w => w is "integration" or "keys").Order(StringComparer.Ordinal)];

    private async Task MoveAsync(Database db, string project, string organization) =>
        await OwnerAsync(db, $"select set_config('levee.platform', 'on', true); update projects set organization_id = '{organization}' where id = '{project}'");

    private async Task LeaveOrganizationAsync(Database db, string organization, string subject) =>
        await OwnerAsync(db, $"delete from levee_parent_membership where parent = '{organization}' and subject = '{subject}'");

    [Fact]
    public async Task A_member_of_an_organization_alone_consents_in_a_projects_subscope_and_the_delegate_acts_there_through_a_refresh()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.Subscopes("live", "test").PartitionNames(partition => new NamePartition(partition)));
        using var http = Connector(app);
        var oda = await UserAsync(app, "oda@example.test", "Correct-horse-61");
        await OrganizationsAsync(db, ("acme", "acme-org"), ("rocket", "acme-org"), ("comet", "other-org"));
        await OrgMemberAsync(db, "acme-org", oda, "viewer");

        var flow = Start();
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "oda@example.test", "Correct-horse-61"));
        var page = await PageOfAsync(http, location);

        // Each project under the organization, each with its sub-scopes, through the organization; none under another, and no
        // organization's key in the page.
        Assert.Equal(["acme", "acme:live", "acme:test", "rocket", "rocket:live", "rocket:test"], Radios(page));
        Assert.Contains("One project, through an organization", page, StringComparison.Ordinal);
        Assert.Matches("value=\"acme:live\"[^>]*/> Acme Corporation \\(live\\)</label>", page);
        Assert.DoesNotContain("acme-org", page, StringComparison.Ordinal);
        Assert.Equal(["integration"], Granted(page));

        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("/" + location, UriKind.Relative) } },
            partition: "acme:live"))["code"]!);
        var token = tokens.GetProperty("access_token").GetString();
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme:live", token));
        Assert.Contains("scope.violation", await ToolAsync(http, "identity_tenant_read", "acme", token), StringComparison.Ordinal);
        var renewed = await RenewAsync(http, tokens);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "acme:live", renewed.GetProperty("access_token").GetString()));
        Assert.Contains("in Acme Corporation (live):", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);

        // Out of the organization, its refresh is refused.
        await LeaveOrganizationAsync(db, "acme-org", oda);
        Assert.Equal("invalid_grant", (await RenewAsync(http, renewed)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_member_of_a_project_and_its_organization_is_offered_it_once_granted_what_either_role_grants()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var pia = await UserAsync(app, "pia@example.test", "Correct-horse-62");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "acme-org"));
        await OrgMemberAsync(db, "acme-org", pia, "keyholder");
        await MemberAsync(db, "rocket", pia, "viewer");

        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "pia@example.test", "Correct-horse-62"));
        var page = await PageOfAsync(http, location);

        // Their own project first, once; the organization's other project after it, granting its role's word alone.
        Assert.Equal(["rocket", "comet"], Radios(page));
        Assert.Equal(["integration", "keys"], Granted(page));
        Assert.Empty(Omitted(page));
        var comet = await SelectAsync(http, location, page, "Show what it gets there", "comet");
        Assert.Equal("comet", Checked(comet));
        Assert.Equal(["keys"], Granted(comet));
        Assert.Equal(["integration"], Omitted(comet));

        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("/" + location, UriKind.Relative) } },
            partition: "rocket"))["code"]!);
        Assert.Equal(["integration", "keys"], WordsOf(tokens));
    }

    [Fact]
    public async Task The_consent_page_leaves_out_what_the_roles_there_dont_grant_and_a_refresh_never_grows_past_it()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var vic = await UserAsync(app, "vic@example.test", "Correct-horse-63");
        await MemberAsync(db, "acme", vic, "viewer");

        var flow = Start(scope: "integration keys");
        var asked = await SignedInAsync(http, flow.Authorize, "vic@example.test", "Correct-horse-63");
        var page = await PageOfAsync(http, ConsentLocation(asked));
        Assert.Equal(["integration"], Granted(page));
        Assert.Equal(["keys"], Omitted(page));
        Assert.Contains("Left out: your roles there don't allow it", page, StringComparison.Ordinal);

        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, asked))["code"]!);
        Assert.Equal(["integration"], WordsOf(tokens));
        Assert.Contains("integration", tokens.GetProperty("scope").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("keys", tokens.GetProperty("scope").GetString(), StringComparison.Ordinal);

        // Their role grows: the consent stays what it granted, refresh after refresh.
        await RoleAsync(db, "acme", vic, "owner");
        var renewed = await RenewAsync(http, tokens);
        Assert.Equal(["integration"], WordsOf(renewed));
        Assert.NotEqual("ok", await ToolAsync(http, "identity_keys_list", "acme", renewed.GetProperty("access_token").GetString()));
    }

    [Fact]
    public async Task A_consent_whose_partition_grants_none_of_what_was_asked_is_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var kit = await UserAsync(app, "kit@example.test", "Correct-horse-64");
        await MemberAsync(db, "acme", kit, "keyholder");

        var asked = await SignedInAsync(http, Start(scope: "integration").Authorize, "kit@example.test", "Correct-horse-64");
        var page = await PageOfAsync(http, ConsentLocation(asked));
        Assert.Contains("Your roles there allow none of what it asks.", page, StringComparison.Ordinal);
        Assert.Equal(["integration"], Omitted(page));
        Assert.DoesNotContain("value=\"allow\"", page, StringComparison.Ordinal);

        var refused = Returned(await AnswerAsync(http, asked));
        Assert.Equal("invalid_scope", refused["error"]);
        Assert.Contains("access.beyond_issuer", refused["error_description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_comes_back_to_the_page_when_what_it_grants_changed_after_the_page_was_shown()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var max = await UserAsync(app, "max@example.test", "Correct-horse-65");
        await MemberAsync(db, "acme", max, "viewer");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "acme-org"));
        await OrgMemberAsync(db, "acme-org", max, "keyholder");

        // A role grown between showing and answering: nothing granted, the page again with what it grants now.
        var flow = Start(scope: "integration keys");
        var asked = await SignedInAsync(http, flow.Authorize, "max@example.test", "Correct-horse-65");
        using var grown = await AnswerAsync(http, asked, partition: "acme", meanwhile: () => RoleAsync(db, "acme", max, "owner"));
        Assert.Equal(HttpStatusCode.SeeOther, grown.StatusCode);
        var again = WebUtility.HtmlDecode(await http.GetStringAsync(grown.Headers.Location!.ToString().TrimStart('/'), Ct));
        Assert.Contains("Nothing was allowed yet", again, StringComparison.Ordinal);
        Assert.Equal("acme", Checked(again));
        Assert.Equal(["integration", "keys"], Granted(again));
        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, grown, partition: "acme"))["code"]!);
        Assert.Equal(["integration", "keys"], WordsOf(tokens));

        // Another radio of the same page, granting other words than the page showed: shown first, then answered.
        var other = Start(scope: "integration keys");
        using var moved = await AnswerAsync(http, await http.GetAsync(other.Authorize, Ct), partition: "rocket");
        Assert.Equal(HttpStatusCode.SeeOther, moved.StatusCode);
        var rocket = WebUtility.HtmlDecode(await http.GetStringAsync(moved.Headers.Location!.ToString().TrimStart('/'), Ct));
        Assert.Equal("rocket", Checked(rocket));
        Assert.Equal(["keys"], Granted(rocket));
        Assert.Equal(["keys"], WordsOf(await ExchangeAsync(http, other, Returned(await AnswerAsync(http, moved, partition: "rocket"))["code"]!)));

        // An organization's membership revoked as the page is answered: the page again, its projects gone.
        var revoked = Start(scope: "integration keys");
        var shown = await http.GetAsync(revoked.Authorize, Ct);
        using var gone = await AnswerAsync(http, shown, partition: "comet", meanwhile: () => LeaveOrganizationAsync(db, "acme-org", max));
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Equal(["acme"], Radios(WebUtility.HtmlDecode(await http.GetStringAsync(gone.Headers.Location!.ToString().TrimStart('/'), Ct))));

        // A form with no page's seal (one an earlier release rendered, or one edited): the page again, nothing granted.
        var unsealed = Start(scope: "integration");
        using var bare = await AnswerAsync(http, await http.GetAsync(unsealed.Authorize, Ct), tamper: f => f.Remove("levee_shown"));
        Assert.Equal(HttpStatusCode.SeeOther, bare.StatusCode);
    }

    [Fact]
    public async Task A_project_moved_out_of_reach_ends_the_consent_at_its_code_and_at_its_refresh_and_a_direct_membership_keeps_it()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var lou = await UserAsync(app, "lou@example.test", "Correct-horse-66");
        await OrganizationsAsync(db, ("rocket", "acme-org"), ("comet", "acme-org"), ("dust", "acme-org"));
        await OrgMemberAsync(db, "acme-org", lou, "owner");

        // Moved between consent and code: the code is refused.
        var early = Start(scope: "integration keys");
        var code = Returned(await AnswerAsync(http, await SignedInAsync(http, early.Authorize, "lou@example.test", "Correct-horse-66"), partition: "comet"))["code"]!;
        await MoveAsync(db, "comet", "other-org");
        Assert.Equal("invalid_grant", (await ExchangeAsync(http, early, code)).GetProperty("error").GetString());

        // Moved between token and refresh: refused there too, and its calls with it.
        var late = Start(scope: "integration keys");
        var tokens = await ExchangeAsync(http, late, Returned(await AnswerAsync(http, await http.GetAsync(late.Authorize, Ct), partition: "rocket"))["code"]!);
        Assert.Equal("ok", await ToolAsync(http, "identity_keys_list", "rocket", tokens.GetProperty("access_token").GetString()));
        await MoveAsync(db, "rocket", "other-org");
        Assert.Contains("scope.member", await ToolAsync(http, "identity_keys_list", "rocket", tokens.GetProperty("access_token").GetString()), StringComparison.Ordinal);
        Assert.Equal("invalid_grant", (await RenewAsync(http, tokens)).GetProperty("error").GetString());

        // A member of the project too keeps the consent past the move, held to their own role there.
        await MemberAsync(db, "dust", lou, "viewer");
        var kept = Start(scope: "integration keys");
        var held = await ExchangeAsync(http, kept, Returned(await AnswerAsync(http, await http.GetAsync(kept.Authorize, Ct), partition: "dust"))["code"]!);
        Assert.Equal(["integration", "keys"], WordsOf(held));
        await MoveAsync(db, "dust", "other-org");
        var renewed = await RenewAsync(http, held);
        Assert.Equal(["integration", "keys"], WordsOf(renewed));
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "dust", renewed.GetProperty("access_token").GetString()));
        Assert.Contains("scope.role", await ToolAsync(http, "identity_keys_list", "dust", renewed.GetProperty("access_token").GetString()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Many_organizations_projects_are_offered_a_page_at_a_time_and_none_the_member_doesnt_reach()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.PartitionNames(partition => new NamePartition(partition)));
        using var http = Connector(app);
        var ned = await UserAsync(app, "ned@example.test", "Correct-horse-67");
        var other = await UserAsync(app, "ola@example.test", "Correct-horse-68");
        (string Project, string Organization)[] projects =
        [
            .. Enumerable.Range(0, 70).Select(i => ($"a{i:D3}", "org-a")),
            .. Enumerable.Range(0, 40).Select(i => ($"b{i:D3}", "org-b")),
            .. Enumerable.Range(0, 5).Select(i => ($"z{i:D3}", "org-z")),
        ];
        await OrganizationsAsync(db, projects);
        await OrgMemberAsync(db, "org-a", ned, "viewer");
        await OrgMemberAsync(db, "org-b", ned, "viewer");
        await OrgMemberAsync(db, "org-z", other, "viewer");
        await MemberAsync(db, "mine", ned, "viewer");
        await MemberAsync(db, "theirs", other, "viewer");

        NamePartitionHandler.Asked.Clear();
        var flow = Start();
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "ned@example.test", "Correct-horse-67"));
        var first = await PageOfAsync(http, location);
        Assert.Equal(51, Radios(first).Count);
        Assert.Equal("mine", Radios(first)[0]);
        Assert.Equal(51, NamePartitionHandler.Asked.Count);
        var second = await SelectAsync(http, location, first, "Show more");
        var third = await SelectAsync(http, location, second, "Show more");
        Assert.DoesNotContain("Show more", third, StringComparison.Ordinal);

        List<string> all = [.. Radios(first), .. Radios(second).Where(r => r != Checked(second)), .. Radios(third).Where(r => r != Checked(third))];
        Assert.Equal(["mine", .. projects.Where(p => p.Organization != "org-z").Select(p => p.Project)], all);
        Assert.DoesNotContain(all, p => p.StartsWith('z') || p == "theirs");

        // A project on the last page is consented to as any; reconnecting, it's offered on the first, chosen.
        var tokens = await ExchangeAsync(http, flow, Returned(await AllowAsync(http, third, "b039"))["code"]!);
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "b039", tokens.GetProperty("access_token").GetString()));
        var reconnect = await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start().Authorize, Ct)));
        Assert.Contains("b039", Radios(reconnect));
        Assert.Equal("b039", Checked(reconnect));
        Assert.Equal(52, Radios(reconnect).Count);

        // Another member's organization's project, posted, isn't one offered.
        var crafted = Start();
        Assert.Equal("access_denied", Returned(await AnswerAsync(http, await http.GetAsync(crafted.Authorize, Ct), partition: "z001"))["error"]);
    }

    [Fact]
    public async Task A_consent_page_answered_by_an_earlier_release_would_find_its_request_isnt_the_one_kept()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var amy = await UserAsync(app, "amy@example.test", "Correct-horse-69");
        await MemberAsync(db, "acme", amy, "viewer");

        var asked = await SignedInAsync(http, Start(scope: "integration keys").Authorize, "amy@example.test", "Correct-horse-69");
        var page = await http.GetStringAsync(ConsentLocation(asked), Ct);
        var posted = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        var kept = await KeptAsync(db, asked);

        // 0.32 compares the request kept, without its own two fields, with the client's fields posted: the marker is kept, never posted.
        Assert.Equal("1", kept["levee_reach"]);
        Assert.DoesNotContain("levee_reach", posted.Keys);
        string[] earlier = ["levee_words", "levee_staff"];
        string[] answers = ["levee_consent", "levee_decision", "levee_partition", "levee_word", "levee_shown", "levee_select", "__RequestVerificationToken"];
        var client = posted.Where(p => !answers.Contains(p.Key) && !earlier.Contains(p.Key)).ToDictionary();
        Assert.NotEqual(kept.Where(p => !earlier.Contains(p.Key)).Count(), client.Count);

        // A request an earlier release kept, shown here, is marked so from then on.
        var id = Guid.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(new Uri(Origin), asked.Headers.Location!).Query)["id"]!);
        await OwnerAsync(db, $"update identity.levee_consent_requests set request = request - 'levee_reach' where id = '{id}'");
        Assert.False((await KeptAsync(db, asked)).ContainsKey("levee_reach"));
        await http.GetStringAsync(ConsentLocation(asked), Ct);
        Assert.Equal("1", (await KeptAsync(db, asked))["levee_reach"]);
    }

    private static async Task<Dictionary<string, string>> KeptAsync(Database db, HttpResponseMessage asked)
    {
        await using var identity = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);
        await identity.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select request::text from identity.levee_consent_requests where id = $1", identity);
        read.Parameters.Add(new() { Value = Guid.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(new Uri(Origin), asked.Headers.Location!).Query)["id"]!) });
        return JsonSerializer.Deserialize<Dictionary<string, string>>((string)(await read.ExecuteScalarAsync(Ct))!)!;
    }

    [Fact]
    public async Task On_a_schema_without_the_reach_or_its_grant_the_page_offers_a_members_own_partitions_and_says_so_once_until_upgraded()
    {
        var db = await DatabaseAsync();
        var lines = new Lines();
        await using var app = await ThirdPartyHostAsync(db, services: s => s.AddSingleton<ILoggerProvider>(lines));
        using var http = Connector(app);
        var gil = await UserAsync(app, "gil@example.test", "Correct-horse-70");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", gil, "viewer");
        await MemberAsync(db, "acme", gil, "viewer");
        var reach = LeveeSchema.MembershipReach("public");
        int Warnings() => lines.All.Count(l => l.StartsWith("The consent page offers members only", StringComparison.Ordinal));

        // Granted but its grant not run again (the Tool's grants still to come): their own alone, said once.
        await OwnerAsync(db, $"revoke execute on function {reach} from app");
        var asked = await SignedInAsync(http, Start().Authorize, "gil@example.test", "Correct-horse-70");
        Assert.Equal(["acme"], Radios(await PageOfAsync(http, ConsentLocation(asked))));
        Assert.Equal(["acme"], Radios(await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start().Authorize, Ct)))));
        Assert.Equal(1, Warnings());

        // The grants run, under the running Host: the organization's project is offered from the next page on.
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        Assert.Equal(["acme", "rocket"], Radios(await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start().Authorize, Ct)))));

        // A schema from before it (0.32's): their own alone, said again; the Tool's grants run on it as they do.
        await OwnerAsync(db, $"drop function {reach}");
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        Assert.Equal(["acme"], Radios(await PageOfAsync(http, ConsentLocation(await http.GetAsync(Start().Authorize, Ct)))));
        Assert.Equal(2, Warnings());
        // A consent there still grants what the member holds.
        var flow = Start();
        Assert.NotNull(Returned(await AnswerAsync(http, await http.GetAsync(flow.Authorize, Ct)))["code"]);
    }
}
