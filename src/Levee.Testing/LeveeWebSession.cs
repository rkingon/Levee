using System.Globalization;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Levee.Testing;

/// <summary>
/// A web's signed-in session, for a test of a web whose sign-in is <c>AddLeveeSignIn</c>: the cookie the web would have set
/// once its identity provider signed the caller in, made by the web's own cookie scheme (its name, its key ring, its chunks),
/// holding an access token of the test's as the session's. Sent as the request's <c>Cookie</c> header, the
/// web's pages run as that caller, and every platform call carries it as the bearer, with no provider.
/// </summary>
[Brief("Signing people in, in production (staff, members, customers: a password, a passkey, an external login)",
    Shape = "request.Headers.Add(\"Cookie\", await LeveeWebSession.CookieAsync(web.Services, \"<your-access-token>\", (\"sub\", \"ada\"), (\"levee_caller\", \"person\"))): the web's own cookie, holding that access token for an hour, which each platform call forwards as its bearer; assert what the stubbed platform was sent.",
    Index = "`LeveeWebSession.CookieAsync(...)` in a web's test",
    Doc = "docs/web.md#Signing in")]
public static class LeveeWebSession
{
    /// <summary>
    /// A <c>Cookie</c> header value signing a test's requests in to the web whose services are <paramref name="web"/>
    /// (<c>WebApplicationFactory.Services</c>), as the identity provider would have: <paramref name="claims"/> the identity
    /// token's (<c>("sub", "ada")</c>, <c>("levee_caller", "person")</c>, at least <c>sub</c>), <paramref name="accessToken"/>
    /// the session's, good for an hour. It holds no refresh token, so it's the session's until the web's <c>Recheck</c> (five
    /// minutes by default), as long as a test runs.
    /// </summary>
    public static async Task<string> CookieAsync(IServiceProvider web, string accessToken, params (string Claim, string Value)[] claims)
    {
        ArgumentNullException.ThrowIfNull(web);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ArgumentNullException.ThrowIfNull(claims);
        if (!claims.Any(c => c.Claim == LeveeClaims.Subject && !string.IsNullOrWhiteSpace(c.Value)))
        {
            throw new ArgumentException("A session names who signed in. Fix: pass (\"sub\", \"<your-subject>\") among the claims.", nameof(claims));
        }
        await using var scope = web.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("web.test");
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var options = scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>();
        var properties = new AuthenticationProperties();
        LeveeSignIn.Begin(properties, now, options);
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = accessToken },
            new AuthenticationToken { Name = "expires_at", Value = now.AddHours(1).ToString("o", CultureInfo.InvariantCulture) },
        ]);
        var identity = new ClaimsIdentity(claims.Select(c => new Claim(c.Claim, c.Value)), "Levee.Testing", LeveeClaims.Subject, null);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
        var cookies = SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]);
        return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
    }
}
