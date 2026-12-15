using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The provider's own sign-ins, which carry no guest: a person signs in as themselves, once per proof, through any client and
/// under the provider's mount; a guest's cookie of an earlier release is never written back, and signs no device in.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A cookie of the provider's put in <paramref name="http"/>'s jar, as a browser holding it sends it.</summary>
    private static void Holding(HttpClient http, string cookies)
    {
        Assert.True(Jars.TryGetValue(http, out var jar));
        foreach (var cookie in cookies.Split("; "))
        {
            jar.Put(new Uri("https://localhost/"), cookie);
        }
    }

    /// <summary>Whether <paramref name="response"/> writes Identity's own cookie, or deletes it.</summary>
    private static bool WritesIdentitysCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith(".AspNetCore.Identity.Application", StringComparison.Ordinal));

    [Fact]
    public async Task A_spent_code_signs_in_once_however_often_its_verification_is_sent_again()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var http = Client(app);
        var address = Address();
        using var asked = await http.GetAsync(Authorization.New().Url, Ct);
        var back = HttpUtility.ParseQueryString(At(asked).Query)["ReturnUrl"]!;
        using (await SendCodeAsync(http, address, back))
        {
        }
        var code = Outbox.Last(address);

        // Its answer lost: the browser still holds the flow its code was for, and sends the same code again.
        using var first = await LostAsync(http, () => VerifyAsync(http, address, code));
        using var again = await VerifyAsync(http, address, code);
        using (await SendCodeAsync(http, address, back))
        {
        }
        using var fresh = await VerifyAsync(http, address);

        Assert.StartsWith(back, first.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.False(WritesIdentitysCookie(again));
        Assert.StartsWith(back, fresh.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guests_cookie_an_earlier_release_wrote_is_never_written_back_over_a_person_signing_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var guest = await SubjectOfAsync(http, await GuestAsync(http));
        Holding(http, await ProviderGuestCookieAsync(app, guest));

        // A page of the provider's the guest's cookie asks for, answered after the person signed in on another tab.
        using var page = await http.GetAsync("Identity/Account/Login", Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.False(WritesIdentitysCookie(page));
    }

    /// <summary>A request sent with the cookies <paramref name="http"/> held earlier (<paramref name="sent"/>), its answer reaching the browser now.</summary>
    private static async Task<HttpResponseMessage> SentEarlierAsync(WebApplication app, HttpClient http, string sent, HttpRequestMessage request)
    {
        using var raw = new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") };
        request.Headers.Add("Cookie", sent);
        var response = await raw.SendAsync(request, Ct);
        Assert.True(Jars.TryGetValue(http, out var jar));
        foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            jar.Put(new Uri("https://localhost/"), set);
        }
        return response;
    }

    private static string Sending(HttpClient http) => Jars.TryGetValue(http, out var jar) ? jar.Header(new Uri("https://localhost/")) : "";

    [Fact]
    public async Task A_sign_out_confirmed_under_a_guests_cookie_an_earlier_release_wrote_ends_its_sign_in_and_leaves_a_person_who_signed_in_since()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var guest = await SubjectOfAsync(http, tokens);
        Holding(http, await ProviderGuestCookieAsync(app, guest, Sid(tokens)));
        var page = await http.GetStringAsync("Identity/Account/Logout", Ct);
        var asGuest = Sending(http);
        var person = await SubjectOfAsync(http, await CodeSignInAsync(http, Address()));

        // The sign-out, sent with the guest's cookie before the person signed in on another tab, answered last.
        using var signedOut = await SentEarlierAsync(app, http, asGuest, new HttpRequestMessage(HttpMethod.Post, "Identity/Account/Logout")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value }),
        });
        var next = Authorization.New();
        using var asked = await http.GetAsync(next.Url, Ct);

        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.False(WritesIdentitysCookie(signedOut));
        Assert.Equal(person, await SubjectOfAsync(http, await RedeemAsync(http, next, asked)));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.levee_ended_sessions where session = '{Sid(tokens)}' and subject = '{guest}'"));
    }

    [Fact]
    public async Task A_web_ending_its_guests_session_under_a_guests_cookie_an_earlier_release_wrote_leaves_a_person_who_signed_in_since()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var guest = await SubjectOfAsync(http, tokens);
        Holding(http, await ProviderGuestCookieAsync(app, guest, Sid(tokens)));
        var asGuest = Sending(http);
        var person = await SubjectOfAsync(http, await CodeSignInAsync(http, Address()));

        // The web's end of the guest's session, naming it, sent with the guest's cookie and answered after the person signed in.
        using var ended = await SentEarlierAsync(app, http, asGuest, new HttpRequestMessage(HttpMethod.Get,
            $"connect/endsession?post_logout_redirect_uri={Uri.EscapeDataString(WebSignedOut)}&id_token_hint={Uri.EscapeDataString(tokens.GetProperty("id_token").GetString()!)}"));
        var next = Authorization.New();
        using var asked = await http.GetAsync(next.Url, Ct);

        Assert.StartsWith(WebSignedOut, ended.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.False(WritesIdentitysCookie(ended));
        Assert.Equal(person, await SubjectOfAsync(http, await RedeemAsync(http, next, asked)));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.levee_ended_sessions where session = '{Sid(tokens)}' and subject = '{guest}'"));
    }

    [Fact]
    public async Task A_guests_cookie_whose_guest_was_swept_signs_no_one_in_and_deletes_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var guest = await SubjectOfAsync(http, await GuestAsync(http));
        Holding(http, await ProviderGuestCookieAsync(app, guest));
        // Its account and its row gone, as the sweep leaves a guest it removed an hour on.
        await OwnerAsync(db, $"""delete from identity.levee_guests where subject = '{guest}'; delete from identity."AspNetUsers" where "Id" = '{guest}';""");

        // A request its cookie sent, answered after a person signed in on another tab.
        using var page = await http.GetAsync(Authorization.New().Url, Ct);

        Assert.Equal("/Identity/Account/Login", At(page).AbsolutePath);
        Assert.False(WritesIdentitysCookie(page));
    }

    [Fact]
    public async Task A_native_apps_guest_cookie_from_0_14_signs_no_one_in_and_is_left_as_it_is()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        var handedOff = await SubjectOfAsync(native, (await GuestGrantAsync(native)).Body);
        string cookie;
        using (var scope = app.Services.CreateScope())
        {
            // As 0.14 wrote one for a native app's guest carried into its sign-in, its own deadline beside it.
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
            scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext = http;
            var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IsPersistent = true };
            (properties.Items[Accounts.Method], properties.Items[Accounts.SignInId]) = (Accounts.GuestMethod, Guid.NewGuid().ToString("N"));
            properties.Items["levee.until"] = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().SignInAsync(
                (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(handedOff))!, properties, Accounts.GuestMethod);
            cookie = string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()])
                .Select(c => $"{c.Name}={c.Value}"));
        }
        using var browser = Client(app);
        Holding(browser, cookie);

        using var asked = await browser.GetAsync(Authorization.New().Url, Ct);

        Assert.Equal("/Identity/Account/Login", At(asked).AbsolutePath);
        Assert.False(WritesIdentitysCookie(asked));
    }

    [Fact]
    public async Task A_device_approved_from_a_browser_holding_a_guests_cookie_asks_the_person_to_sign_in_and_the_guest_goes_on()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        using var device = Client(app);
        var asked = await DeviceAsync(device, cli);
        var userCode = asked.GetProperty("user_code").GetString()!;
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var guest = await SubjectOfAsync(http, tokens);
        Holding(http, await ProviderGuestCookieAsync(app, guest));
        var address = Address();

        using var verification = await http.GetAsync($"Identity/Account/Device?user_code={Uri.EscapeDataString(userCode)}", Ct);
        var back = HttpUtility.ParseQueryString(At(verification).Query)["ReturnUrl"]!;
        using (await SendCodeAsync(http, address, back))
        using (var verified = await VerifyAsync(http, address))
        {
            Assert.Equal(back, verified.Headers.Location!.ToString());
        }
        using var approved = await AnswerAsync(http, userCode, allow: true);
        var polled = await PollAsync(device, cli, asked);

        Assert.Equal("/Identity/Account/Login", At(verification).AbsolutePath);
        Assert.Contains("user_code=", back, StringComparison.Ordinal);
        Assert.Equal("Person", (await SendAsync(device, "identity.whoami", new { }, Access(polled))).Body.GetProperty("kind").GetString());
        Assert.Equal("Visitor", (await SendAsync(http, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("kind").GetString());
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest + "->", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_login_chosen_for_an_account_the_person_has_is_confirmed_through_a_clients_sign_in_under_the_providers_mount()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Vouching, services: TestProviderAdded, pathBase: "/auth");
        HttpClient Mounted()
        {
            var http = new HttpClient(new Cookies(app.GetTestServer().CreateHandler())) { BaseAddress = new Uri("https://localhost/auth/") };
            return http;
        }
        static Uri Absolute(HttpResponseMessage response) => new(new Uri("https://localhost/"), response.Headers.Location!);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using (var first = Mounted())
        {
            using (await SendCodeAsync(first, address, "/auth/"))
            using (var signedUp = await VerifyAsync(first, address))
            {
                Assert.Equal(HttpStatusCode.Redirect, signedUp.StatusCode);
            }
        }
        using var http = Mounted();
        http.DefaultRequestHeaders.Add("X-Test-Login", $"{key}|Ada|{Address()}|true");
        var authorization = Authorization.New();

        using var signIn = await http.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(Absolute(signIn).Query)["ReturnUrl"]!;
        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", back));
        using var asked = await http.GetAsync(Absolute(challenged), Ct);
        using var link = await PostAsync(http, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using (await http.GetAsync(Absolute(link), Ct))
        using (await SendCodeAsync(http, address, back))
        {
        }
        using var signedIn = await VerifyAsync(http, address);
        using var confirm = await http.GetAsync(Absolute(signedIn), Ct);
        var page = await confirm.Content.ReadAsStringAsync(Ct);
        // The form posts back the way the sign-in returns: the authorization, bound to it.
        var onward = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page, "name=\"ReturnUrl\" value=\"([^\"]*)\"").Groups[1].Value);
        using var added = await PostAsync(http, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", Nonce(page)), ("ReturnUrl", onward));
        using var coded = await http.GetAsync(Absolute(added), Ct);

        Assert.StartsWith("/auth/Identity/Account/ExternalLogin?handler=Confirm", signedIn.Headers.Location?.ToString(), StringComparison.Ordinal);
        // The authorization's own parameters, as they were, and the proof of the sign-in the confirmation went on from.
        var returned = added.Headers.Location!.ToString();
        Assert.Equal(back.Split('?')[0], returned.Split('?')[0]);
        var (sent, given) = (HttpUtility.ParseQueryString(back.Split('?')[1]), HttpUtility.ParseQueryString(returned.Split('?')[1]));
        Assert.All(sent.AllKeys, k => Assert.Equal(sent[k], given[k]));
        Assert.NotNull(given["levee_proved"]);
        Assert.StartsWith(Web, coded.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.NotNull(HttpUtility.ParseQueryString(coded.Headers.Location!.Query)["code"]);
        Assert.Equal(await AccountOfAsync(app, address), await HolderOfAsync(app, key));
    }
}
