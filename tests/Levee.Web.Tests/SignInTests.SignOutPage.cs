using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// The sign-out's own page (<c>GET /_levee/sign-out</c>), which Levee's pages link to: its form carries the browser's own
/// antiforgery token, never one that replaces the browser's cookie, so a link to it from elsewhere changes nothing of who the
/// browser is.
/// </summary>
public sealed partial class SignInTests
{
    private string AntiforgeryCookie => _web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name!;

    private static IReadOnlyList<SetCookieHeaderValue> Written(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) ? [.. SetCookieHeaderValue.ParseList([.. set])] : [];

    [Fact]
    public async Task The_sign_out_page_reached_without_the_browsers_antiforgery_cookie_steps_once_on_its_own_site_and_mints_none_before()
    {
        await WebAsync();

        // A link from another site: the browser's Strict cookies stay behind.
        using var arrived = await SendAsync("/_levee/sign-out?returnUrl=%2Fbye", cookie: null, browser: null);
        var page = await arrived.Content.ReadAsStringAsync(Ct);
        var step = Written(arrived).Single(c => c.Name.Value!.StartsWith(".Levee.SignOutStep.", StringComparison.Ordinal));
        var refresh = WebUtility.HtmlDecode(Regex.Match(page, "<meta http-equiv=\"refresh\" content=\"0;url=([^\"]+)\"").Groups[1].Value);
        // The same address carried here from elsewhere, its step cookie not with it: nothing minted, nothing refreshed.
        using var forged = await SendAsync(refresh, cookie: null, browser: null);
        // The page's own refresh, on its site: a browser holding no antiforgery cookie is given its first.
        using var stepped = await SendAsync(refresh, cookie: $"{step.Name}={step.Value}", browser: null);
        var form = await stepped.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        Assert.Equal(SameSiteMode.Strict, step.SameSite);
        Assert.DoesNotContain(Written(arrived), c => c.Name == AntiforgeryCookie);
        Assert.StartsWith("/_levee/sign-out?returnUrl=%2Fbye&step=", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain(Written(forged), c => c.Name == AntiforgeryCookie);
        Assert.DoesNotContain("http-equiv=\"refresh\"", await forged.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains(Written(stepped), c => c.Name == AntiforgeryCookie);
        Assert.Contains("action=\"/_levee/sign-out\"", form, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/bye\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_out_page_reached_with_the_browsers_antiforgery_cookie_keeps_it_and_its_form_signs_out()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var person = await SignedInAsync(madeHere: false);

        using var page = await SendAsync("/_levee/sign-out?returnUrl=%2Fbye", person);
        var token = WebUtility.HtmlDecode(Regex.Match(await page.Content.ReadAsStringAsync(Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/_levee/sign-out")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/bye")]),
        };
        request.Headers.Add("Cookie", Browsed(person).Header);
        using var signedOut = await client.SendAsync(request, Ct);

        Assert.DoesNotContain(Written(page), c => c.Name == AntiforgeryCookie);
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Contains(_asked, a => a.Contains("token=the-refresh", StringComparison.Ordinal));
    }
}
