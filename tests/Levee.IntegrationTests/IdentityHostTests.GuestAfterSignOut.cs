using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary>
/// A browser whose person signed out from a page of the web's own (the web's sign-out page, an endpoint's sign-out through the
/// provider's, or the sign-in's own landing signing them straight out) starts a new guest on its first form after: never told
/// to try again.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>An app's sign-in whose landing signs its person straight out (nothing to be signed in to), as an app's rule may.</summary>
    private static void MapLanding(WebApplication web)
    {
        web.MapGet("/attempt", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/land" }, [OpenIdConnectDefaults.AuthenticationScheme]));
        web.MapGet("/land", (HttpContext http) => http.User.LeveeCaller() is Caller.Person ? LeveeSignIn.SignOut("/anyone") : Results.Text("not a person"));
    }

    [Theory]
    [InlineData(true, "page")]
    [InlineData(true, "endpoint")]
    [InlineData(true, "landing")]
    [InlineData(false, "page")]
    [InlineData(false, "endpoint")]
    [InlineData(false, "landing")]
    public async Task A_browser_whose_person_signed_out_starts_a_new_guest_on_its_first_form(bool guestFirst, string signOut)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", map: MapLanding);
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var api = Client(host);
        var guest = guestFirst ? await SubjectAsync(host, (await StartAsync(browser)).Token) : null;

        if (signOut == "landing")
        {
            using var landed = await WebCodeSignInAsync(browser, Address(), start: "/attempt");
            Assert.Equal("https://web.test/anyone", landed.RequestMessage!.RequestUri!.ToString());
        }
        else
        {
            using var signedIn = await WebCodeSignInAsync(browser, Address());
            Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
            if (signOut == "page")
            {
                var form = await browser.GetStringAsync("https://web.test/form", Ct);
                using var _ = await browser.PostAsync("https://web.test" + AppSignIn.SignOut, new FormUrlEncodedContent(
                    [KeyValuePair.Create("__RequestVerificationToken", form)]), Ct);
            }
            else
            {
                using var _ = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
            }
        }
        Assert.Equal("no one", await browser.GetStringAsync("https://web.test/anyone", Ct));

        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start")
        {
            Headers = { { "Idempotency-Key", Guid.CreateVersion7().ToString() }, { "RequestVerificationToken", token } },
        };
        using var started = await browser.SendAsync(request, Ct);
        var body = await started.Content.ReadAsStringAsync(Ct);

        Assert.True(started.StatusCode == HttpStatusCode.OK, $"{started.StatusCode}: {body}");
        Assert.StartsWith("Guest:", body, StringComparison.Ordinal);
        var now = (await SendAsync(api, "identity.whoami", new { }, body["Guest:".Length..])).Body;
        Assert.Equal("Visitor", now.GetProperty("kind").GetString());
        Assert.NotEqual(guest, now.GetProperty("subject").GetString());
    }

    /// <summary>
    /// As a browser keeps its cookies (Strict only along a same-site chain): signed out from the web's own page, its first form
    /// after makes the guest at once and a new tab's is that guest; signed out at the sign-in's landing, reached from the
    /// provider's redirect without the browser's antiforgery cookie, its first form reserves its own first, as before.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_browser_as_it_keeps_its_cookies_starts_its_next_guest_after_a_sign_out_in_any_tab(bool guestFirst, bool atLanding)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        using var platform = host.GetTestServer().CreateClient();
        platform.BaseAddress = new Uri("https://localhost/");
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", map: w =>
        {
            MapModel(w, platform);
            MapLanding(w);
        });
        await using var _web = web;
        using var browser = new ModelBrowser(host, web);
        string? guest = null;
        if (guestFirst)
        {
            var (_, noted) = await FirstFormAsync(browser);
            browser.Keep(ModelWeb, noted);
            guest = (await noted.Content.ReadAsStringAsync(Ct)).Split(':')[1];
        }
        var (callback, answer) = await SignInToCallbackAsync(browser, Address(), atLanding ? "/attempt" : AppSignIn.SignIn + "?returnUrl=/whoami");
        browser.Keep(callback, answer);
        var (landed, _) = await ArriveAsync(browser, new Hop(HttpMethod.Get, new Uri(callback, answer.Headers.Location!), ModelProvider, SameSite: false));
        landed.Dispose();
        if (!atLanding)
        {
            using var form = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, "/form"), ModelWeb, SameSite: true), Ct);
            browser.Keep(ModelWeb, form);
            var (signedOut, _) = await ArriveAsync(browser, new Hop(HttpMethod.Post, new Uri(ModelWeb, AppSignIn.SignOut), ModelWeb, SameSite: true,
                Headers: [("RequestVerificationToken", await form.Content.ReadAsStringAsync(Ct))]));
            signedOut.Dispose();
        }
        Assert.StartsWith("no one", await WhoAsync(browser));

        var (_, first) = await FirstFormAsync(browser);
        browser.Keep(ModelWeb, first);
        if (atLanding)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
            (_, first) = await FirstFormAsync(browser);
            browser.Keep(ModelWeb, first);
        }
        var made = await first.Content.ReadAsStringAsync(Ct);
        // A new tab's first form: the same browser, its guest the one just made.
        var (_, tab) = await FirstFormAsync(browser);

        Assert.True(first.StatusCode == HttpStatusCode.OK, $"{first.StatusCode}: {made}");
        Assert.NotEqual(guest, made.Split(':')[1]);
        Assert.Equal(made.Split(':')[1], (await tab.Content.ReadAsStringAsync(Ct)).Split(':')[1]);
    }
}
