using System.Net;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The default consent page as staff use it: words grouped, every word or a group's selected and counted without script and
/// without answering the consent; a reconnection starting from what they last granted that client there; and a call handing out
/// words its connection lacks challenged for them, so the client asks, the person consents, and the call goes through again.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly string[] CredentialWords = ["integration", "levee.credentials.read", "levee.credentials.write"];

    private Task<WebApplication> CredentialsHostAsync(Database db) =>
        ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staff: true, staffAccess: CredentialWords);

    /// <summary>A staff consent's page, from a fresh sign-in for <paramref name="scope"/>: the flow, the page and its form.</summary>
    private static async Task<(Flow Flow, string Page, List<KeyValuePair<string, string>> Form)> StaffPageAsync(HttpClient http, string email, string password,
        string scope, string clientId = ClientId, string resource = Mcp)
    {
        var flow = Start(clientId, resource, scope);
        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, email, password));
        return (flow, page, form);
    }

    /// <summary>The page's answer allowed with <paramref name="words"/>, and the token its code is exchanged for.</summary>
    private static async Task<string> AllowedAsync(HttpClient http, Flow flow, List<KeyValuePair<string, string>> form, string clientId = ClientId, string resource = Mcp,
        params string[] words)
    {
        var tokens = await ExchangeAsync(http, flow, Returned(await SelectedAsync(http, form, words))["code"]!, clientId, resource);
        Assert.True(tokens.TryGetProperty("access_token", out var token), tokens.ToString());
        return token.GetString()!;
    }

    /// <summary>A selection posted where the page's own buttons post it: the page shown again, with its form.</summary>
    private static async Task<(string Page, List<KeyValuePair<string, string>> Form)> SelectOnPageAsync(HttpClient http, string page,
        List<KeyValuePair<string, string>> form, string command, params string[] ticked)
    {
        var action = WebUtility.HtmlDecode(SelectAction().Match(page).Groups[1].Value);
        using var shown = await http.PostAsync(action.TrimStart('/'), new FormUrlEncodedContent([.. form, KeyValuePair.Create("levee_select", command),
            .. ticked.Select(w => KeyValuePair.Create("levee_word", w))]), Ct);
        var again = await shown.Content.ReadAsStringAsync(Ct);
        Assert.True(shown.StatusCode == HttpStatusCode.OK, again);
        return (again, [.. Hidden().Matches(again).Select(m => KeyValuePair.Create(WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)))]);
    }

    private static string Count(string page) => WebUtility.HtmlDecode(CountWritten().Match(page).Groups[1].Value);

    [System.Text.RegularExpressions.GeneratedRegex("formaction=\"([^\"]+)\"")]
    private static partial System.Text.RegularExpressions.Regex SelectAction();

    [System.Text.RegularExpressions.GeneratedRegex("<span class=\"consent-count-written\">([^<]+)</span>")]
    private static partial System.Text.RegularExpressions.Regex CountWritten();

    [Fact]
    public async Task Every_word_or_a_groups_is_selected_and_counted_on_the_page_itself_and_the_consent_is_still_answered_once()
    {
        var db = await DatabaseAsync();
        await using var app = await CredentialsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-91");
        // A client parameter named as the page's own address would be: the selection's consent is still the address's.
        var flow = Start(scope: string.Join(' ', CredentialWords));
        flow = flow with { Authorize = flow.Authorize + "&id=00000000-0000-0000-0000-000000000001" };
        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-91"));

        var (levee, leveeForm) = await SelectOnPageAsync(http, page, form, "all:levee");
        var (none, _) = await SelectOnPageAsync(http, levee, leveeForm, "none", "integration", "levee.credentials.read");
        var (all, allForm) = await SelectOnPageAsync(http, levee, leveeForm, "all");
        var (counted, _) = await SelectOnPageAsync(http, all, allForm, "count", "levee.credentials.write");
        var (unknown, _) = await SelectOnPageAsync(http, all, allForm, "everything", "integration");
        // A form whose token no longer holds is the same consent's page again, nothing answered.
        var stale = form.Select(f => f.Key == "__RequestVerificationToken" ? KeyValuePair.Create(f.Key, "stale") : f).ToList();
        using var expired = await http.PostAsync(WebUtility.HtmlDecode(SelectAction().Match(page).Groups[1].Value).TrimStart('/'),
            new FormUrlEncodedContent([.. stale, KeyValuePair.Create("levee_select", "all")]), Ct);
        var token = await AllowedAsync(http, flow, allForm, words: CredentialWords);
        using var again = await SelectedAsync(http, allForm, CredentialWords);

        Assert.Equal(["integration", "levee"], GroupLegend().Matches(page).Select(m => m.Groups[1].Value));
        Assert.Equal([("integration", false), ("levee.credentials.read", true), ("levee.credentials.write", true)], Words(levee).Select(w => (w.Word, w.Ticked)));
        Assert.All(Words(none), w => Assert.False(w.Ticked));
        Assert.All(Words(all), w => Assert.True(w.Ticked));
        Assert.Equal("Selected: 3 · Change data: 2", Count(all));
        Assert.Equal("Selected: 1 · Change data: 1", Count(counted));
        Assert.Equal([("integration", true), ("levee.credentials.read", false), ("levee.credentials.write", false)], Words(unknown).Select(w => (w.Word, w.Ticked)));
        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Contains("/Identity/Account/Consent?id=", expired.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains("expired=1", expired.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000001", expired.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(token);
        Assert.Equal("access_denied", Returned(again)["error"]);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<fieldset class=\"consent-group\">\\s*<legend>([^<]+)</legend>")]
    private static partial System.Text.RegularExpressions.Regex GroupLegend();

    [Fact]
    public async Task A_staff_reconnection_starts_from_what_they_last_granted_that_client_there_and_marks_the_rest_new()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock),
            map: a => a.MapPost("/second", () => "second").LeveeResource("Second", "integration").LeveeStaffAccess(OpsWords));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-92");
        await StaffAsync(app, "lee.ops@example.test", "Correct-horse-93");
        const string both = "ops.read ops.write";

        var (first, firstPage, firstForm) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-92", both);
        await AllowedAsync(http, first, firstForm, words: ["ops.read", "ops.write"]);
        // Past the connection's deadline: an expiry keeps what was chosen.
        clock.Advance(TimeSpan.FromHours(2));
        var (second, secondPage, secondForm) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-92", both);
        await AllowedAsync(http, second, secondForm, words: ["ops.read"]);
        var (_, narrowed, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-92", both);
        using var lee = Connector(app);
        var (_, another, _) = await StaffPageAsync(lee, "lee.ops@example.test", "Correct-horse-93", both);
        var (_, otherClient, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-92", both, clientId: "https://client.example/oauth/prefers-a-key.json");
        var (_, otherResource, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-92", both, resource: "https://app.test/second");

        // The first connection: reads selected, writes not, nothing new.
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(firstPage));
        // Again: what was granted, the write ticked by hand included.
        Assert.Equal([("ops.read", true, false, false), ("ops.write", true, true, false)], Words(secondPage));
        Assert.Contains("What you allowed it last time is selected", secondPage, StringComparison.Ordinal);
        // A word left unticked last time is new, never ticked for them.
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, true)], Words(narrowed));
        // Never another staff member's choice, another client's or another resource's.
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(another));
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(otherClient));
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(otherResource));
    }

    [Fact]
    public async Task A_remembered_choice_goes_with_an_explicit_revocation_or_a_new_grant_and_a_read_become_a_write_isnt_ticked()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-94");
        const string both = "ops.read ops.write";
        async Task ConnectBothAsync()
        {
            var (flow, _, form) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-94", both);
            await AllowedAsync(http, flow, form, words: ["ops.read", "ops.write"]);
        }

        await ConnectBothAsync();
        // As if the write had read when it was granted: remembered so, it's not ticked now it writes.
        await OwnerAsync(db, $"update identity.levee_staff_choices set writes = '{{}}' where subject = '{kim}'");
        var (_, readThen, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-94", both);
        await ConnectBothAsync();
        using (var scope = app.Services.CreateScope())
        {
            var consents = scope.ServiceProvider.GetRequiredService<ConsentList>();
            Assert.True(await consents.RevokeAsync(kim, Assert.Single(await consents.OfAsync(kim, Ct), c => c.Staff).Id, Ct));
        }
        var (_, revoked, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-94", both);
        await ConnectBothAsync();
        await StaffRevokedAsync(app, grant);
        await StaffGrantAsync(app, "kim.ops@example.test");
        var (_, regranted, _) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-94", both);

        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(readThen));
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(revoked));
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(regranted));
    }

    [Fact]
    public async Task A_write_is_granted_only_from_the_page_that_showed_it_as_one()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-95");
        const string both = "ops.read ops.write";

        // A form without what its page showed (one an earlier Host rendered): a write ticked on it is refused, a read alone isn't.
        var (_, _, form) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-95", both);
        using var unshown = await SelectedAsync(http, [.. form.Where(f => f.Key != "levee_shown")], "ops.read", "ops.write");
        var (readFlow, _, readForm) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-95", both);
        var read = await AllowedAsync(http, readFlow, [.. readForm.Where(f => f.Key != "levee_shown")], words: ["ops.read"]);
        // What another consent's page showed vouches for nothing here.
        var (_, _, earlier) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-95", both);
        var (_, _, later) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-95", both);
        using var borrowed = await SelectedAsync(http, [.. later.Where(f => f.Key != "levee_shown"), earlier.Single(f => f.Key == "levee_shown")], "ops.write");
        // A box posted ticked by a form that can't vouch for it is unticked when the page is shown again.
        var (_, page, again) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-95", both);
        var (recounted, _) = await SelectOnPageAsync(http, page, [.. again.Where(f => f.Key != "levee_shown")], "count", "ops.read", "ops.write");

        Assert.Equal("invalid_scope", Returned(unshown)["error"]);
        Assert.NotEmpty(read);
        Assert.Equal("invalid_scope", Returned(borrowed)["error"]);
        Assert.Equal([("ops.read", true), ("ops.write", false)], Words(recounted).Select(w => (w.Word, w.Ticked)));
    }

    [Fact]
    public async Task A_call_handing_out_a_word_its_connection_lacks_is_challenged_for_it_and_goes_through_once_its_person_consents_again()
    {
        var db = await DatabaseAsync();
        await using var app = await CredentialsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-96");
        string[] administration = ["levee.credentials.read", "levee.credentials.write"];
        var (flow, _, form) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-96", string.Join(' ', administration));
        var token = await AllowedAsync(http, flow, form, words: administration);
        object Issue(object access) => Call("levee_keys_issue", new { request = Guid.NewGuid(), scopeKey = "acme", access });

        var lacking = await McpAsync(http, "tools/call", Issue(new[] { "integration" }), token);
        // Words the resource doesn't offer staff, Levee's own handed out, or a value of the wrong shape: the call's own refusal.
        var unoffered = await McpAsync(http, "tools/call", Issue(new[] { "keys" }), token);
        var reserved = await McpAsync(http, "tools/call", Issue(new[] { "integration", "levee.credentials.read" }), token);
        var malformed = await McpAsync(http, "tools/call", Issue("integration"), token);
        // The client asks for what the challenge named: what it holds starts ticked, what it lacks is new.
        var scope = System.Text.RegularExpressions.Regex.Match(lacking.Challenge!, "scope=\"([^\"]+)\"").Groups[1].Value;
        var (stepUp, page, stepUpForm) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-96", scope);
        var widened = await AllowedAsync(http, stepUp, stepUpForm, words: CredentialWords);
        var retried = await McpAsync(http, "tools/call", Issue(new[] { "integration" }), widened);

        Assert.Equal(HttpStatusCode.Forbidden, lacking.Status);
        Assert.Contains("error=\"insufficient_scope\", scope=\"integration levee.credentials.read levee.credentials.write\"", lacking.Challenge, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(unoffered.Challenge), unoffered.Challenge);
        Assert.Contains("access.beyond_issuer", Tool(unoffered.Body), StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(reserved.Challenge), reserved.Challenge);
        Assert.Contains("access.reserved", Tool(reserved.Body), StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(malformed.Challenge), malformed.Challenge);
        Assert.True(Failed(malformed.Body), malformed.Body.ToString());
        Assert.Equal([("integration", false, true, true), ("levee.credentials.read", true, false, false), ("levee.credentials.write", true, true, false)], Words(page));
        Assert.False(Failed(retried.Body), retried.Body.ToString());
        Assert.Contains("receipt", Tool(retried.Body), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task What_a_call_lacks_is_judged_by_its_token_and_a_members_challenge_only_names_what_their_roles_grant()
    {
        var db = await DatabaseAsync();
        await using var app = await CredentialsHostAsync(db);
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-97");
        string[] administration = ["levee.credentials.read", "levee.credentials.write"];
        var (flow, _, form) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-97", string.Join(' ', administration));
        var token = await AllowedAsync(http, flow, form, words: administration);
        // The consent holds a word its token doesn't (as a narrowed refresh's token would): what's lacking is the token's.
        await OwnerAsync(db, $"""
            update identity."OpenIddictAuthorizations" set "Scopes" = '["integration","levee.credentials.read","levee.credentials.write"]'
            where "Subject" = '{kim}' and "Status" = 'valid'
            """);
        var lacking = await McpAsync(http, "tools/call", Call("levee_keys_issue", new { request = Guid.NewGuid(), scopeKey = "acme", access = new[] { "integration" } }), token);
        using var member = Connector(app);
        var viewer = await UserAsync(app, "vic@example.test", "Correct-horse-98");
        await MemberAsync(db, "acme", viewer, "viewer");
        var viewerToken = (await ConnectAsync(member, "vic@example.test", "Correct-horse-98")).GetProperty("access_token").GetString();
        var beyondRole = await McpAsync(member, "tools/call", Call("identity_keys_list", new { scope = "acme" }), viewerToken);

        Assert.Contains("error=\"insufficient_scope\", scope=\"integration levee.credentials.read levee.credentials.write\"", lacking.Challenge, StringComparison.Ordinal);
        // The viewer's roles grant no "keys": consenting again can't give it, so the call's own refusal answers.
        Assert.True(string.IsNullOrEmpty(beyondRole.Challenge), beyondRole.Challenge);
        Assert.True(Failed(beyondRole.Body), beyondRole.Body.ToString());
    }

    [Fact]
    public async Task An_apps_own_consent_page_selects_through_its_state_on_a_moved_page_and_the_consent_still_waits_for_its_answer()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staff: true, staffAccess: CredentialWords,
            identity: o =>
            {
                o.Paths.Pages.Consent = "/allow";
                o.Pages.Consent<AppConsent>();
            });
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-90");
        var flow = Start(scope: string.Join(' ', CredentialWords));

        using var asked = await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-90");
        var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
        var select = RenderedForm(page, "id", "select");
        using var selected = await SubmitAsync(http, select, Origin, (ConsentState.SelectField, "all:levee"));
        var again = await selected.Content.ReadAsStringAsync(Ct);
        var answer = RenderedForm(again, "id", "answer");
        using var answered = await SubmitAsync(http, answer, Origin, (ConsentState.WordField, "levee.credentials.read"), (ConsentState.WordField, "levee.credentials.write"),
            (ConsentState.DecisionField, ConsentState.Allow));

        Assert.StartsWith("/allow?id=", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/allow?id=", select.Action, StringComparison.Ordinal);
        Assert.Contains("handler=Select", select.Action, StringComparison.Ordinal);
        Assert.Contains("<p data-selected>levee.credentials.read</p>", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
        Assert.Contains("<p data-selected>levee.credentials.read levee.credentials.write</p>", again, StringComparison.Ordinal);
        Assert.NotNull(Returned(answered)["code"]);
    }
}
