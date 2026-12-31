using System.Net;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.IntegrationTests;

/// <summary>An app's own consent page: one written before a member's organizations were offered, and one that shows them.</summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A consent page that shows where each partition is reached, what's left out, and chooses before answering.</summary>
    private sealed class AppReachConsent : LeveePage<ConsentState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            AppLayout(builder, "App consent", Said(State.Refused) + (State.Changed ? "<p data-changed></p>" : "")
                + $"<p data-words>{string.Join(' ', State.Words.Select(w => w.Word))}</p><p data-omitted>{string.Join(' ', State.Omitted.Select(w => w.Word))}</p>"
                + string.Concat(State.Partitions.Select(p => $"""<p data-key="{WebUtility.HtmlEncode(p.Key)}" data-level="{p.Level}" data-direct="{p.Direct}" data-parent="{WebUtility.HtmlEncode(p.Parent ?? "")}" data-chosen="{p.Chosen}"></p>""")), b =>
                {
                    var radios = string.Concat(State.Partitions.Select(p => $"""<input type="radio" name="{ConsentState.PartitionField}" value="{WebUtility.HtmlEncode(p.Key)}" />"""));
                    Form(b, State.Answer, "answer", radios);
                    Form(b, State.Choose, "choose", radios);
                    Form(b, State.More, "more", "");
                });
    }

    private async Task<(WebApplication App, HttpClient Http, string Subject)> ReachPagesAsync<TPage>(Database db) where TPage : LeveePage<ConsentState>
    {
        var app = await ThirdPartyHostAsync(db, identity: o => o.Pages.Consent<TPage>());
        var http = Connector(app);
        var subject = await UserAsync(app, "rae@example.test", "Correct-horse-71");
        await MemberAsync(db, "acme", subject, "viewer");
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await OrgMemberAsync(db, "acme-org", subject, "keyholder");
        return (app, http, subject);
    }

    [Fact]
    public async Task An_apps_consent_page_written_before_organizations_were_offered_answers_one_after_it_shows_its_words()
    {
        var db = await DatabaseAsync();
        var (app, http, _) = await ReachPagesAsync<AppConsent>(db);
        await using var _app = app;
        using var _http = http;

        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "rae@example.test", "Correct-horse-71"));
        var html = await http.GetStringAsync(location, Ct);
        Assert.Contains("on Example tenant: integration</p>", html, StringComparison.Ordinal);

        // Another radio than the one whose words it showed: the page again, that one first, its words shown; then answered.
        using var moved = await SubmitAsync(http, RenderedForm(html, "id", "answer"), Origin, (ConsentState.PartitionField, "rocket"), (ConsentState.DecisionField, ConsentState.Allow));
        Assert.Equal(HttpStatusCode.SeeOther, moved.StatusCode);
        var again = await http.GetStringAsync(moved.Headers.Location!.ToString().TrimStart('/'), Ct);
        Assert.Contains("on Example tenant: keys</p>", again, StringComparison.Ordinal);
        Assert.Equal("rocket", Partition().Match(again).Groups[1].Value);
        var code = Returned(await SubmitAsync(http, RenderedForm(again, "id", "answer"), Origin, (ConsentState.PartitionField, Partition().Match(again).Groups[1].Value),
            (ConsentState.DecisionField, ConsentState.Allow)))["code"]!;
        Assert.Equal(["keys"], WordsOf(await ExchangeAsync(http, flow, code)));
    }

    [Fact]
    public async Task An_apps_consent_page_shows_each_partitions_reach_what_its_left_out_and_chooses_before_answering()
    {
        var db = await DatabaseAsync();
        var (app, http, _) = await ReachPagesAsync<AppReachConsent>(db);
        await using var _app = app;
        using var _http = http;

        var flow = Start(scope: "integration keys");
        var location = ConsentLocation(await SignedInAsync(http, flow.Authorize, "rae@example.test", "Correct-horse-71"));
        var html = await http.GetStringAsync(location, Ct);
        Assert.Contains("<p data-words>integration</p><p data-omitted>keys</p>", html, StringComparison.Ordinal);
        Assert.Contains("""<p data-key="acme" data-level="Partition" data-direct="True" data-parent="" data-chosen="True"></p>""", html, StringComparison.Ordinal);
        Assert.Contains("""<p data-key="rocket" data-level="Partition" data-direct="False" data-parent="acme-org" data-chosen="False"></p>""", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"more\"", html, StringComparison.Ordinal);

        // Choosing answers nothing: the page again, the choice's words shown.
        using var chose = await SubmitAsync(http, RenderedForm(html, "id", "choose"), Origin, (ConsentState.PartitionField, "rocket"));
        Assert.Equal(HttpStatusCode.OK, chose.StatusCode);
        var rocket = await chose.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<p data-words>keys</p><p data-omitted>integration</p>", rocket, StringComparison.Ordinal);
        Assert.Contains("""<p data-key="rocket" data-level="Partition" data-direct="False" data-parent="acme-org" data-chosen="True"></p>""", rocket, StringComparison.Ordinal);
        Assert.DoesNotContain("data-changed", rocket, StringComparison.Ordinal);

        var code = Returned(await SubmitAsync(http, RenderedForm(rocket, "id", "answer"), Origin, (ConsentState.PartitionField, "rocket"), (ConsentState.DecisionField, ConsentState.Allow)))["code"]!;
        Assert.Equal(["keys"], WordsOf(await ExchangeAsync(http, flow, code)));
    }

    [Fact]
    public async Task An_apps_consent_page_written_before_paging_offers_every_partition_of_the_members_own()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, identity: o => o.Pages.Consent<AppConsent>());
        using var http = Connector(app);
        var ivo = await UserAsync(app, "ivo@example.test", "Correct-horse-72");
        var own = Enumerable.Range(0, 55).Select(i => $"own{i:D2}").ToList();
        foreach (var partition in own)
        {
            await MemberAsync(db, partition, ivo, "viewer");
        }

        var flow = Start();
        var html = await http.GetStringAsync(ConsentLocation(await SignedInAsync(http, flow.Authorize, "ivo@example.test", "Correct-horse-72")), Ct);
        Assert.Equal(own, Radios(html));
        var code = Returned(await SubmitAsync(http, RenderedForm(html, "id", "answer"), Origin, (ConsentState.PartitionField, "own54"), (ConsentState.DecisionField, ConsentState.Allow)))["code"]!;
        Assert.Equal("ok", await ToolAsync(http, "identity_tenant_read", "own54", (await ExchangeAsync(http, flow, code)).GetProperty("access_token").GetString()));
    }
}
