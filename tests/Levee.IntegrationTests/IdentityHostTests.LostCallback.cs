using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary>
/// A sign-in that moved the guest's work, its last answer (the person's cookie) lost: the browser's next sign-in carries the same
/// move, which only its member recovers; and a guest's start from another site, after a first form's answer was lost, is that guest.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly Uri ModelProvider = new("https://localhost/");

    /// <summary>A web of the funnel's, writing a form's note at <c>/note</c> and answering who the browser is at <c>/whoami</c>.</summary>
    private static async Task<(WebApplication Web, HttpClient Platform)> FunnelWebAsync(WebApplication host, ModelFaults? faults = null, TimeSpan? recheck = null)
    {
        var platform = host.GetTestServer().CreateClient();
        platform.BaseAddress = new Uri("https://localhost/");
        var (web, _) = await WebAsync(host, recheck: recheck ?? TimeSpan.FromMinutes(5), client: "funnel",
            backchannel: faults is null ? null : inner => new ModelBackchannel(inner, faults), map: w => MapModel(w, platform));
        return (web, platform);
    }

    /// <summary>A form rendered and posted as the browser's first write: its note's key, and the answer (not yet delivered).</summary>
    private static async Task<(Guid Key, HttpResponseMessage Answer)> FirstFormAsync(ModelBrowser browser)
    {
        using var form = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/form"), ModelWeb, SameSite: true), Ct);
        browser.Keep(ModelWeb, form);
        var key = Guid.CreateVersion7();
        var answer = await browser.SendAsync(new Hop(HttpMethod.Post, new Uri(ModelWeb, "/note"), ModelWeb, SameSite: true,
            Headers: [("Idempotency-Key", key.ToString()), ("RequestVerificationToken", await form.Content.ReadAsStringAsync(Ct))]), Ct);
        return (key, answer);
    }

    /// <summary>The web's sign-in by an emailed code, up to the callback's answer (not delivered): the callback's request and its answer.</summary>
    private static async Task<(Uri Callback, HttpResponseMessage Answer)> SignInToCallbackAsync(ModelBrowser browser, string address, string from = LeveeSignIn.SignInPath + "?returnUrl=/whoami")
    {
        var (login, at) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, from), ModelWeb, SameSite: true));
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        using var verified = await CodeAtLoginAsync(browser, login, at, address);
        using var authorized = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelProvider, verified.Headers.Location!), ModelProvider, SameSite: true), Ct);
        browser.Keep(ModelProvider, authorized);
        var callback = authorized.Headers.Location!;
        return (callback, await browser.SendAsync(new Hop(HttpMethod.Get, callback, ModelProvider, SameSite: false), Ct));
    }

    private static async Task<string> WhoAsync(ModelBrowser browser)
    {
        using var who = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/whoami"), ModelWeb, SameSite: true), Ct);
        browser.Keep(ModelWeb, who);
        return await who.Content.ReadAsStringAsync(Ct);
    }

    [Fact]
    public async Task A_sign_in_whose_last_answer_was_lost_after_it_moved_the_guest_is_recovered_by_its_member_and_no_one_else()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var (web, platform) = await FunnelWebAsync(host);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var (ada, bea) = (Address(), Address());
        var (key, noted) = await FirstFormAsync(browser);
        browser.Keep(ModelWeb, noted);
        var guest = (await noted.Content.ReadAsStringAsync(Ct)).Split(':')[1];

        // Ada's sign-in moves the guest's work; its answer, her cookie, never reaches the browser.
        var (_, lost) = await SignInToCallbackAsync(browser, ada);
        Assert.Equal(HttpStatusCode.Redirect, lost.StatusCode);
        lost.Dispose();
        // Bea signs in on that browser: refused, the work Ada's to recover.
        var (_, byBea) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, byBea);
        var whileBea = await WhoAsync(browser);
        var (_, byAda) = await SignInToCallbackAsync(browser, ada);
        browser.Keep(ModelWeb, byAda);

        Assert.Equal(HttpStatusCode.BadRequest, byBea.StatusCode);
        Assert.StartsWith("no one", whileBea, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, byAda.StatusCode);
        Assert.Equal($"Person:{await AccountOfAsync(host, ada)}", await WhoAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{await AccountOfAsync(host, ada)}"]);
        Assert.Equal([key], Outbox.MovedNotes[guest]);
    }

    [Fact]
    public async Task A_browser_that_signs_out_after_a_lost_last_answer_lets_the_next_person_sign_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var (web, platform) = await FunnelWebAsync(host);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var (ada, bea) = (Address(), Address());
        var (_, noted) = await FirstFormAsync(browser);
        browser.Keep(ModelWeb, noted);
        var (_, lost) = await SignInToCallbackAsync(browser, ada);
        lost.Dispose();
        using var form = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/form"), ModelWeb, SameSite: true), Ct);
        browser.Keep(ModelWeb, form);

        // The browser signs out: what Ada's sign-in moved stays hers, and the browser is free.
        var (signedOut, _) = await ArriveAsync(browser, new Hop(HttpMethod.Post, new Uri(ModelWeb, LeveeSignIn.SignOutPath), ModelWeb, SameSite: true,
            Headers: [("RequestVerificationToken", await form.Content.ReadAsStringAsync(Ct))]));
        signedOut.Dispose();
        var (_, byBea) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, byBea);

        Assert.Equal(HttpStatusCode.Redirect, byBea.StatusCode);
        Assert.Equal($"Person:{await AccountOfAsync(host, bea)}", await WhoAsync(browser));
    }

    /// <summary>The links a page offers, by their text.</summary>
    private static Dictionary<string, string> Links(string page) =>
        System.Text.RegularExpressions.Regex.Matches(page, "<a href=\"([^\"]+)\">([^<]+)</a>")
            .ToDictionary(m => m.Groups[2].Value, m => WebUtility.HtmlDecode(m.Groups[1].Value));

    /// <summary>
    /// Bea, refused on a browser whose last sign-in (Ada's) moved its guest's work and lost its answer, is shown both ways out,
    /// and each works: Ada finishing from it (<paramref name="finish"/>), or the browser signing out from it, after which Bea
    /// signs in.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sign_in_refused_after_a_lost_last_answer_names_both_ways_out_and_each_works(bool finish)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var (web, platform) = await FunnelWebAsync(host);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var (ada, bea) = (Address(), Address());
        var (_, noted) = await FirstFormAsync(browser);
        browser.Keep(ModelWeb, noted);
        var (_, lost) = await SignInToCallbackAsync(browser, ada);
        lost.Dispose();
        var (_, byBea) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, byBea);
        var ways = Links(await byBea.Content.ReadAsStringAsync(Ct));

        if (finish)
        {
            var (_, byAda) = await SignInToCallbackAsync(browser, ada, from: ways["Finish signing in"]);
            browser.Keep(ModelWeb, byAda);
            Assert.Equal(HttpStatusCode.Redirect, byAda.StatusCode);
            Assert.Equal($"Person:{await AccountOfAsync(host, ada)}", await WhoAsync(browser));
            return;
        }
        // Followed from the refusal's own page: a navigation of the web's site.
        var (confirm, _) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, ways["Sign out"]), ModelWeb, SameSite: true));
        var form = await confirm.Content.ReadAsStringAsync(Ct);
        var token = System.Text.RegularExpressions.Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var returnUrl = System.Text.RegularExpressions.Regex.Match(form, "name=\"returnUrl\" value=\"([^\"]+)\"").Groups[1].Value;
        var (provider, asked) = await ArriveAsync(browser, new Hop(HttpMethod.Post, new Uri(ModelWeb, LeveeSignIn.SignOutPath), ModelWeb, SameSite: true,
            Form: [("__RequestVerificationToken", token), ("returnUrl", WebUtility.HtmlDecode(returnUrl))]));
        // Bea's try signed her in at the provider: its own sign-out asks her too, and she confirms.
        var confirming = await provider.Content.ReadAsStringAsync(Ct);
        provider.Dispose();
        var (signedOut, at) = await ArriveAsync(browser, new Hop(HttpMethod.Post, asked, asked, SameSite: true,
            Form: [("__RequestVerificationToken", Antiforgery().Match(confirming).Groups[1].Value),
                ("ReturnUrl", WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(confirming, "name=\"ReturnUrl\" value=\"([^\"]*)\"").Groups[1].Value))]));
        var landed = await signedOut.Content.ReadAsStringAsync(Ct);
        signedOut.Dispose();
        var (_, again) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, again);

        Assert.Equal(["Finish signing in", "Sign out"], ways.Keys.Order());
        Assert.Equal("/Identity/Account/Logout", asked.AbsolutePath);
        Assert.Equal((ModelWeb.Host, "/whoami"), (at.Host, at.AbsolutePath));
        Assert.StartsWith("no one", landed, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal($"Person:{await AccountOfAsync(host, bea)}", await WhoAsync(browser));
    }

    [Fact]
    public async Task A_guests_start_from_another_site_after_a_first_forms_answer_was_lost_is_that_forms_guest_and_starts_no_other()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var (web, platform) = await FunnelWebAsync(host);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var (key, noted) = await FirstFormAsync(browser);
        var guest = (await noted.Content.ReadAsStringAsync(Ct)).Split(':')[1];
        noted.Dispose();

        // A link on another site: the browser's Strict antiforgery cookie stays behind until the web's own step.
        var (started, at) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, LeveeSignIn.GuestPath + "?returnUrl=/whoami"),
            new Uri("https://elsewhere.test/"), SameSite: false));

        Assert.Equal("/whoami", at.AbsolutePath);
        Assert.Equal($"Guest:{guest}", await started.Content.ReadAsStringAsync(Ct));
        Assert.Equal([key], await NotesInAsync(db, guest));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from identity.levee_guests where web_client = 'funnel'"));
    }
}
