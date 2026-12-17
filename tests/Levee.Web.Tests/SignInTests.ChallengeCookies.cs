using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// A challenge's correlation and nonce cookies are its callback's to delete: one answered here (a same-site step) sets none, so a
/// sign-in leaves none behind, and another tab's challenge on its way keeps its own.
/// </summary>
public sealed partial class SignInTests
{
    private string[] _nonces = [];

    private static string[] ChallengeCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set)
            ? [.. SetCookieHeaderValue.ParseList([.. set]).Select(c => c.Name.Value!)
                .Where(n => n.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal) || n.StartsWith(".AspNetCore.OpenIdConnect.Nonce.", StringComparison.Ordinal))]
            : [];

    /// <summary>
    /// A sign-in begun by the browser holding <paramref name="jar"/>: its same-site step first when it presents nothing of
    /// this web's, then the challenge, whose pair alone it sets. The provider's state and nonce.
    /// </summary>
    private async Task<(string State, string Nonce)> SignInBegunAsync(Jar jar)
    {
        var challenged = await SendAsync("/account/checkout", jar.Header is { Length: > 0 } held ? held : null, browser: null);
        if (challenged.StatusCode == HttpStatusCode.OK)
        {
            using var page = challenged;
            Assert.Empty(ChallengeCookies(page));
            var (at, _) = await StepAsync(page);
            jar.Apply(page);
            challenged = await SendAsync(at, jar.Header, browser: null);
        }
        using (challenged)
        {
            Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
            Assert.Equal(2, ChallengeCookies(challenged).Length);
            jar.Apply(challenged);
            var asked = System.Web.HttpUtility.ParseQueryString(challenged.Headers.Location!.Query);
            return (asked["state"]!, asked["nonce"]!);
        }
    }

    [Fact]
    public async Task A_sign_in_leaves_no_challenge_cookie_behind_and_two_tabs_signing_in_at_once_each_keep_their_own()
    {
        _provider = form => Task.FromResult(GuestAnswer(caller: "person", subject: "ada",
            nonce: form.Contains("code=first", StringComparison.Ordinal) ? _nonces[0] : _nonces[1]));
        var logs = new CapturedLogs();
        await WebAsync(services: s => s.AddLogging(b => b.AddProvider(logs)));
        var jar = new Jar();

        // A browser presenting nothing of the web's takes the same-site step, which sets no pair of its own.
        var first = await SignInBegunAsync(jar);
        // The other tab's, begun while the first is at the provider: the first's pair in the same jar.
        var second = await SignInBegunAsync(jar);
        _nonces = [first.Nonce, second.Nonce];
        using var firstBack = await CallbackAsync(jar.Header, ("code", "first"), ("state", first.State));
        jar.Apply(firstBack);
        using var secondBack = await CallbackAsync(jar.Header, ("code", "second"), ("state", second.State));
        jar.Apply(secondBack);

        // Each callback's correlation and nonce held: its code redeemed, and its identity token taken.
        Assert.Equal(2, Asked.Count(a => a.Contains("grant_type=authorization_code", StringComparison.Ordinal)));
        Assert.DoesNotContain(logs.Entries, e => e.Category.StartsWith("Microsoft.AspNetCore.Authentication", StringComparison.Ordinal) && e.Level >= LogLevel.Information
            && e.Message.Contains("RemoteAuthentication", StringComparison.Ordinal));
        Assert.DoesNotContain(".AspNetCore.Correlation.", jar.Header, StringComparison.Ordinal);
        Assert.DoesNotContain(".AspNetCore.OpenIdConnect.Nonce.", jar.Header, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_challenge_answered_here_while_another_is_at_the_provider_leaves_the_others_pair_as_it_is()
    {
        _provider = _ => Task.FromResult(GuestAnswer(caller: "person", subject: "ada", nonce: _nonces[0]));
        var logs = new CapturedLogs();
        await WebAsync(services: s => s.AddLogging(b => b.AddProvider(logs)));
        var jar = new Jar();
        var first = await SignInBegunAsync(jar);
        _nonces = [first.Nonce];
        var pair = jar.Header.Split("; ").Where(c => c.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal)
            || c.StartsWith(".AspNetCore.OpenIdConnect.Nonce.", StringComparison.Ordinal)).ToArray();

        // Another tab's request presenting the pending pair alone, nothing else of the web's: answered here with the same-site step.
        using var other = await SendAsync("/account/checkout", string.Join("; ", pair), browser: null);
        jar.Apply(other);
        using var back = await CallbackAsync(jar.Header, ("code", "first"), ("state", first.State));

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Empty(ChallengeCookies(other));
        Assert.Equal(2, pair.Length);
        Assert.All(pair, c => Assert.Contains(c, jar.Header.Split("; ")));
        Assert.Single(Asked, a => a.Contains("code=first", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, e => e.Category.StartsWith("Microsoft.AspNetCore.Authentication", StringComparison.Ordinal)
            && e.Message.Contains("RemoteAuthentication", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_challenge_answered_here_takes_back_its_own_pair_alone_and_keeps_the_apps_cookies_however_named()
    {
        await WebAsync(map: web => web.MapGet("/account/prefs", (HttpContext http) =>
        {
            // The app's own, named as a correlation cookie's prefix is.
            http.Response.Cookies.Append(".AspNetCore.Correlation.prefs", "dark");
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/paid" }, [OpenIdConnectDefaults.AuthenticationScheme]);
        }));

        using var step = await SendAsync("/account/prefs", cookie: null, browser: null);

        Assert.Equal(HttpStatusCode.OK, step.StatusCode);
        Assert.Equal([".AspNetCore.Correlation.prefs"], ChallengeCookies(step));
    }
}
