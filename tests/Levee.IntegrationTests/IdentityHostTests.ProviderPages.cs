using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary>
/// What a browser is shown where the provider can't send it back to a client: an error it can't return, on a page of the
/// provider's with OpenIddict's status, and a sign-out that named nowhere to go, on its signed-out page. Each error that can
/// return still does, and the token endpoint's stay JSON.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<HttpResponseMessage> BrowseAsync(HttpClient http, string path, string? accept = "text/html,application/xhtml+xml,*/*;q=0.8")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accept is not null)
        {
            request.Headers.Accept.ParseAdd(accept);
        }
        return await http.SendAsync(request, Ct);
    }

    [Fact]
    public async Task An_error_that_cant_return_to_its_client_is_a_page_to_a_browser_with_openiddicts_status()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var unknownClient = Authorize.Replace("client_id=web", "client_id=nobody", StringComparison.Ordinal);
        var unknownReturn = Authorize.Replace("web.test%2Fsignin-oidc", "elsewhere.test%2Fsignin-oidc", StringComparison.Ordinal);
        var implicitFlow = Authorize.Replace("response_type=code", "response_type=token", StringComparison.Ordinal);

        using var plain = await BrowseAsync(http, unknownClient, accept: null);
        using var declined = await BrowseAsync(http, unknownClient, accept: "text/html;q=0, text/plain");
        using var page = await BrowseAsync(http, unknownClient);
        using var redirect = await BrowseAsync(http, unknownReturn);
        using var flow = await BrowseAsync(http, implicitFlow);
        using var signOut = await BrowseAsync(http, "connect/endsession?post_logout_redirect_uri=" + Uri.EscapeDataString("https://elsewhere.test/signed-out"));
        // Errors that can go back to the client still do, and the token endpoint's are JSON, whatever the request accepts.
        using var silent = await BrowseAsync(http, Authorize + "&prompt=none");
        using var token = new HttpRequestMessage(HttpMethod.Post, "connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "none", ["client_id"] = "web", ["client_secret"] = "web-secret" }),
        };
        token.Headers.Accept.ParseAdd("text/html");
        using var tokenError = await http.SendAsync(token, Ct);

        var text = await plain.Content.ReadAsStringAsync(Ct);
        Assert.Equal("text/plain", plain.Content.Headers.ContentType!.MediaType);
        Assert.Equal("text/plain", declined.Content.Headers.ContentType!.MediaType);
        var error = text.Split('\n').Single(l => l.StartsWith("error:", StringComparison.Ordinal))["error:".Length..].Trim();
        Assert.Equal(plain.StatusCode, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"<code>{error}</code>", html, StringComparison.Ordinal);
        Assert.Contains("Trace id: <code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("state", html, StringComparison.Ordinal);
        foreach (var local in new[] { redirect, flow, signOut })
        {
            Assert.Equal(HttpStatusCode.BadRequest, local.StatusCode);
            Assert.Equal("text/html", local.Content.Headers.ContentType!.MediaType);
            Assert.Contains("Trace id: <code>", await local.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        Assert.Equal(HttpStatusCode.Redirect, silent.StatusCode);
        Assert.StartsWith(Web + "?", silent.Headers.Location!.ToString(), StringComparison.Ordinal);
        var returned = System.Web.HttpUtility.ParseQueryString(silent.Headers.Location!.Query);
        Assert.Equal(("login_required", "s"), (returned["error"], returned["state"]));
        Assert.Equal("application/json", tokenError.Content.Headers.ContentType!.MediaType);
        Assert.Equal("invalid_grant", (await tokenError.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Signing_out_with_nowhere_to_return_lands_on_the_providers_signed_out_page()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        await UserAsync(app, "di@example.test", "Correct-horse-4");
        var hint = (await SignInAsync(http, "di@example.test", "Correct-horse-4")).GetProperty("id_token").GetString()!;

        using var ended = await http.GetAsync("connect/endsession?id_token_hint=" + Uri.EscapeDataString(hint), Ct);
        using var landed = await http.GetAsync(ended.Headers.Location!.ToString().TrimStart('/'), Ct);
        using var again = await http.GetAsync(Authorize, Ct);

        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.Equal("/Identity/Account/SignedOut", ended.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, landed.StatusCode);
        Assert.Contains("You're signed out", await landed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // Signed out: authorizing again asks for a sign-in.
        Assert.Equal("/Identity/Account/Login", new Uri(new Uri("https://localhost/"), again.Headers.Location!).AbsolutePath);
    }

    [Fact]
    public async Task A_sign_out_confirmed_on_a_host_under_a_path_base_lands_on_its_signed_out_page()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, pathBase: "/auth");
        using var http = new HttpClient(new Cookies(app.GetTestServer().CreateHandler()))
        {
            BaseAddress = new Uri("https://localhost/auth/"),
        };
        await UserAsync(app, "ed@example.test", "Correct-horse-5");
        var login = await http.GetStringAsync("Identity/Account/Login", Ct);
        using (var signedIn = await http.PostAsync("Identity/Account/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["Name"] = "ed@example.test", ["Password"] = "Correct-horse-5", ["ReturnUrl"] = "/auth/",
                   ["__RequestVerificationToken"] = Antiforgery().Match(login).Groups[1].Value,
               }), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        }

        // No hint names who's signing out, so it's asked first, on the provider's page under the base.
        using var asked = await http.GetAsync("connect/endsession", Ct);
        Assert.Equal(HttpStatusCode.Redirect, asked.StatusCode);
        var confirm = new Uri(new Uri("https://localhost/"), asked.Headers.Location!);
        Assert.Equal("/auth/Identity/Account/Logout", confirm.AbsolutePath);
        var page = await http.GetStringAsync(confirm, Ct);
        using var confirmed = await http.PostAsync(confirm, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(confirm.Query)["returnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        using var ended = await http.GetAsync(new Uri(new Uri("https://localhost/"), confirmed.Headers.Location!), Ct);
        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.Equal("/auth/Identity/Account/SignedOut", ended.Headers.Location!.ToString());
        using var landed = await http.GetAsync(new Uri(new Uri("https://localhost/"), ended.Headers.Location!), Ct);
        Assert.Equal(HttpStatusCode.OK, landed.StatusCode);
    }
}
