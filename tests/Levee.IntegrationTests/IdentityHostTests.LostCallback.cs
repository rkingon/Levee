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
    private static async Task<(Uri Callback, HttpResponseMessage Answer)> SignInToCallbackAsync(ModelBrowser browser, string address)
    {
        var (login, at) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(ModelWeb, LeveeSignIn.SignInPath + "?returnUrl=/whoami"), ModelWeb, SameSite: true));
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
