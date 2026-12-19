using System.Net;
using System.Web;
using Levee.Web;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest a first form published after a person's sign-in began, presented by another tab while that sign-in's callback was on
/// its way: the callback writes nothing over it, and its try carries the guest, merged into the person.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly Uri ModelWeb = new("https://web.test/");

    /// <summary>A navigation followed to its page, each response delivered as it comes: the last response and where it was.</summary>
    private static async Task<(HttpResponseMessage Response, Uri At)> ArriveAsync(ModelBrowser browser, Hop hop)
    {
        for (var hops = 0; ; hops++)
        {
            var response = await browser.SendAsync(hop, Ct);
            browser.Keep(hop.Url, response);
            if (response.Headers.Location is { } location && hops < 12)
            {
                // A redirect keeps its navigation's chain: same-site only while every address in it is its initiator's site. A 307
                // sends the same request again, its method and body kept.
                var to = new Uri(hop.Url, location);
                var resent = response.StatusCode == HttpStatusCode.TemporaryRedirect;
                response.Dispose();
                hop = resent ? hop with { Url = to, SameSite = hop.SameSite && hop.From.Host == to.Host }
                    : new Hop(HttpMethod.Get, to, hop.From, SameSite: hop.SameSite && hop.From.Host == to.Host);
                continue;
            }
            if (response.Content.Headers.ContentType?.MediaType == "text/html" && Refresh().Match(await response.Content.ReadAsStringAsync(Ct)) is { Success: true } refresh
                && hops < 12)
            {
                // A page's own refresh is a navigation it starts: from its own site.
                var to = new Uri(hop.Url, WebUtility.HtmlDecode(refresh.Groups[1].Value));
                response.Dispose();
                hop = new Hop(HttpMethod.Get, to, hop.Url, SameSite: hop.Url.Host == to.Host);
                continue;
            }
            return (response, hop.Url);
        }
    }

    /// <summary>A code sign-in from the provider's sign-in page the browser is at: the verification's answer, its way back not followed.</summary>
    private static async Task<HttpResponseMessage> CodeAtLoginAsync(ModelBrowser browser, HttpResponseMessage login, Uri at, string address)
    {
        var token = Antiforgery().Match(await login.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        var provider = new Uri("https://localhost/");
        var code = new Uri(provider, "/Identity/Account/Code");
        using var sent = await browser.SendAsync(new Hop(HttpMethod.Post, new Uri(code + "?handler=Send"), provider, SameSite: true,
            Form: [("Via", "email"), ("Address", address), ("ReturnUrl", HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!), ("__RequestVerificationToken", token)]), Ct);
        browser.Keep(code, sent);
        var verified = await browser.SendAsync(new Hop(HttpMethod.Post, new Uri(code + "?handler=Verify"), provider, SameSite: true,
            Form: [("Code", Outbox.Last(address)), ("__RequestVerificationToken", token)]), Ct);
        browser.Keep(code, verified);
        return verified;
    }

    [Fact]
    public async Task A_guest_presented_while_a_persons_callback_was_on_its_way_is_kept_and_its_try_merges_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var faults = new ModelFaults();
        var (web, platform) = await FunnelWebAsync(host, faults);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var ada = Address();
        using var form = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/form"), ModelWeb, SameSite: true), Ct);
        browser.Keep(ModelWeb, form);
        var (key, token) = (Guid.CreateVersion7(), await form.Content.ReadAsStringAsync(Ct));
        var post = new Hop(HttpMethod.Post, new Uri(ModelWeb, "/note"), ModelWeb, SameSite: true, Headers: [("Idempotency-Key", key.ToString()), ("RequestVerificationToken", token)]);

        // The first form claims the browser, its guest's start held at the provider.
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (faults.HeldGuest, faults.HoldGuest) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), hold);
        var posting = browser.SendAsync(post, Ct);
        await faults.HeldGuest.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Another tab's sign-in begins, finding no guest yet; then the form's guest is published, its answer on its way.
        var (login, at) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, AppSignIn.SignIn + "?returnUrl=/caller"), ModelWeb, SameSite: true));
        hold.SetResult();
        using var noted = await posting;
        using var verified = await CodeAtLoginAsync(browser, login, at, ada);
        using var authorized = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(new Uri("https://localhost/"), verified.Headers.Location!), new Uri("https://localhost/"),
            SameSite: true), Ct);
        // The callback leaves with what the browser holds now; the form's answer arrives, and a tab presents its guest, first.
        var callback = browser.Prepare(new Hop(HttpMethod.Get, authorized.Headers.Location!, new Uri("https://localhost/"), SameSite: false));
        browser.Keep(ModelWeb, noted);
        using (await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/anyone"), ModelWeb, SameSite: true), Ct))
        {
        }
        using var called = await browser.SendAsync(authorized.Headers.Location!, callback, Ct);
        browser.Keep(ModelWeb, called);
        var tryAgain = TryAgain().Match(await called.Content.ReadAsStringAsync(Ct));
        var guest = (await noted.Content.ReadAsStringAsync(Ct)).Split(':')[1];

        Assert.Equal(HttpStatusCode.BadRequest, called.StatusCode);
        Assert.True(tryAgain.Success);
        using (var still = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/caller"), ModelWeb, SameSite: true), Ct))
        {
            Assert.Equal("Guest", await still.Content.ReadAsStringAsync(Ct));
        }
        // Its try carries the guest: merged into the person, the note theirs.
        var (again, againAt) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, WebUtility.HtmlDecode(tryAgain.Groups[1].Value)), ModelWeb, SameSite: true));
        using var reverified = await CodeAtLoginAsync(browser, again, againAt, ada);
        var (signedIn, _) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(new Uri("https://localhost/"), reverified.Headers.Location!), new Uri("https://localhost/"),
            SameSite: true));
        using var replayed = await browser.SendAsync(post, Ct);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{await AccountOfAsync(host, ada)}"]);
        Assert.Equal([key], await NotesInAsync(db, guest));
        Assert.Equal([key], Outbox.MovedNotes[guest]);
        Assert.Equal("person", await replayed.Content.ReadAsStringAsync(Ct));
    }
}
