using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary>
/// A sign-in page's form whose token no longer holds (another tab signed in since it rendered) is the page it was on again,
/// with a fresh token and a notice, never a blank 400, and sent again it goes on.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Expired = "This page expired. Please try again.";

    [Fact]
    public async Task A_sign_in_form_another_tabs_sign_in_outdated_is_its_page_again_and_sent_again_signs_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Codes);
        using var browser = Client(host);
        var (ada, bea) = (Address(), Address());
        var (first, second) = (Authorization.New(), Authorization.New());
        using var one = await browser.GetAsync(first.Url, Ct);
        using var two = await browser.GetAsync(second.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(two).Query)["ReturnUrl"]!;
        // The second tab's page, rendered before the first tab signs in.
        var stale = Antiforgery().Match(await browser.GetStringAsync(At(two).PathAndQuery.TrimStart('/'), Ct)).Groups[1].Value;
        using (await SendCodeAsync(browser, ada, HttpUtility.ParseQueryString(At(one).Query)["ReturnUrl"]!))
        using (await VerifyAsync(browser, ada))
        {
        }

        using var expired = await PostTokenAsync(browser, stale, "Identity/Account/Code", "Send", ("Via", "email"), ("Address", bea), ("ReturnUrl", back));
        var again = At(expired);
        var page = await browser.GetStringAsync(again.PathAndQuery.TrimStart('/'), Ct);
        using var sent = await PostTokenAsync(browser, Antiforgery().Match(page).Groups[1].Value, "Identity/Account/Code", "Send",
            ("Via", "email"), ("Address", bea), ("ReturnUrl", back));
        using var verified = await VerifyAsync(browser, bea);
        using var coded = await browser.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        var person = Access(await RedeemAsync(browser, second, coded));

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal("/Identity/Account/Login", again.AbsolutePath);
        Assert.Equal((back, "1"), (HttpUtility.ParseQueryString(again.Query)["returnUrl"], HttpUtility.ParseQueryString(again.Query)["expired"]));
        Assert.Contains(Expired, page, StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Code", At(sent).AbsolutePath);
        Assert.Equal(await AccountOfAsync(host, bea), await SubjectAsync(host, person));
    }

    [Fact]
    public async Task A_registration_form_outdated_under_a_path_base_is_the_moved_registration_page_again_with_its_own_return()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Codes(m.Passkeys()), identity: o => o.Paths.Pages.Register = "/join", pathBase: "/auth");
        using var browser = new HttpClient(new Cookies(host.GetTestServer().CreateHandler())) { BaseAddress = new Uri("https://localhost/auth/") };
        var register = await browser.GetStringAsync("join?returnUrl=%2Fauth%2Fafter", Ct);
        string Field(string name) => WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(register, $"name=\"{name}\" value=\"([^\"]+)\"").Groups[1].Value);
        (string, string)[] Form(string address) => [("Via", "email"), ("Address", address), ("ReturnUrl", Field("ReturnUrl")), ("FormPage", Field("FormPage"))];
        var other = Address();
        using (await SendCodeAsync(browser, other, "/auth/"))
        using (await VerifyAsync(browser, other))
        {
        }

        using var expired = await PostTokenAsync(browser, Antiforgery().Match(register).Groups[1].Value, "Identity/Account/Code", "Send", Form(Address()));
        var again = At(expired);
        var page = await browser.GetStringAsync(again, Ct);
        using var sent = await PostTokenAsync(browser, Antiforgery().Match(page).Groups[1].Value, "Identity/Account/Code", "Send", Form(Address()));

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal("/auth/join", again.AbsolutePath);
        Assert.Equal(("/auth/after", "1"), (HttpUtility.ParseQueryString(again.Query)["returnUrl"], HttpUtility.ParseQueryString(again.Query)["expired"]));
        Assert.Contains(Expired, page, StringComparison.Ordinal);
        Assert.Equal("/auth/Identity/Account/Code", At(sent).AbsolutePath);
    }

    [Fact]
    public async Task A_registration_form_outdated_on_a_host_that_no_longer_registers_is_the_sign_in_page_again()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Codes);
        using var browser = Client(host);

        using var expired = await PostTokenAsync(browser, "a-token-from-before", "Identity/Account/Code", "Send", ("Via", "email"), ("Address", Address()),
            ("ReturnUrl", "/Identity/Account/Passkeys?add=True&returnUrl=%2Fafter"), ("FormPage", "/Identity/Account/Register?returnUrl=%2Fafter"));
        var again = At(expired);

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal(("/Identity/Account/Login", "/after"), (again.AbsolutePath, HttpUtility.ParseQueryString(again.Query)["returnUrl"]));
        Assert.Contains(Expired, await browser.GetStringAsync(again.PathAndQuery.TrimStart('/'), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_external_logins_form_outdated_is_the_sign_in_page_again_leaving_another_tabs_pending_login_as_it_was()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        using var http = Client(app);
        // A newer tab's external login, still choosing where it goes.
        var written = new DefaultHttpContext { RequestServices = app.Services };
        Assert.True(new PendingLogin("Test", "k", "Test", null, Guid.NewGuid(), "/after").Keep(written));
        var cookie = written.Response.Headers.SetCookie.ToString().Split(';')[0];
        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token = null)
        {
            using var request = new HttpRequestMessage(method, path)
            {
                Content = token is null ? null : new FormUrlEncodedContent([KeyValuePair.Create("ReturnUrl", "/after"), KeyValuePair.Create("__RequestVerificationToken", token)]),
            };
            request.Headers.Add("Origin", "https://localhost");
            request.Headers.Add("Cookie", cookie);
            return await http.SendAsync(request, Ct);
        }

        using var expired = await SendAsync(HttpMethod.Post, "Identity/Account/ExternalLogin?handler=Confirm", "a-token-from-before");
        using var again = await SendAsync(HttpMethod.Get, At(expired).PathAndQuery.TrimStart('/'));

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal(("/Identity/Account/Login", "/after"), (At(expired).AbsolutePath, HttpUtility.ParseQueryString(At(expired).Query)["returnUrl"]));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("to add Test to it", await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(".Levee.Identity.Link", string.Join(";", expired.Headers.Concat(again.Headers).Where(h => h.Key == "Set-Cookie").SelectMany(h => h.Value)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_page_outdated_is_its_own_flow_again_and_its_code_still_signs_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Codes);
        using var browser = Client(host);
        var ada = Address();
        using var sent = await SendCodeAsync(browser, ada);
        var flow = HttpUtility.ParseQueryString(At(sent).Query)["flow"]!;
        var stale = Antiforgery().Match(await browser.GetStringAsync(At(sent).PathAndQuery.TrimStart('/'), Ct)).Groups[1].Value;
        var code = Outbox.Last(ada);
        // Another tab signs someone else in by a code of their own.
        var bea = Address();
        using (await SendCodeAsync(browser, bea))
        using (await VerifyAsync(browser, bea))
        {
        }

        using var expired = await PostTokenAsync(browser, stale, "Identity/Account/Code", "Verify", ("flow", flow), ("Code", code));
        var again = At(expired);
        var page = await browser.GetStringAsync(again.PathAndQuery.TrimStart('/'), Ct);
        using var verified = await PostTokenAsync(browser, Antiforgery().Match(page).Groups[1].Value, "Identity/Account/Code", "Verify", ("flow", flow), ("Code", code));

        Assert.Equal(HttpStatusCode.SeeOther, expired.StatusCode);
        Assert.Equal(("/Identity/Account/Code", flow), (again.AbsolutePath, HttpUtility.ParseQueryString(again.Query)["flow"]));
        Assert.Contains(Expired, page, StringComparison.Ordinal);
        Assert.Contains(ada, page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.Equal("/", verified.Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_passkeys_options_asked_with_an_outdated_token_say_to_reload_never_a_blank_400()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Codes(m.Passkeys()));
        using var browser = Client(host);
        var stale = await FormTokenAsync(browser, "Identity/Account/Login");
        var other = Address();
        using (await SendCodeAsync(browser, other))
        using (await VerifyAsync(browser, other))
        {
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/Login?handler=PasskeyOptions") { Content = new FormUrlEncodedContent([]) };
        request.Headers.Add("RequestVerificationToken", stale);
        using var options = await browser.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, options.StatusCode);
        Assert.Equal("This page expired. Reload it and try again.", await options.Content.ReadAsStringAsync(Ct));
    }
}
