using System.Globalization;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Levee.Testing;

/// <summary>
/// A web's signed-in session, for a test of a web whose sign-in is <c>AddLeveeSignIn</c>: a session whole in the web's own
/// cookie (its name, its key ring, its chunks), holding an access token of the test's, which the web reads as it is with no
/// provider and no session store. Sent as the request's <c>Cookie</c> header, the web's pages run as that caller, and every
/// platform call carries it as the bearer. Only code holding the web's services makes one; a sign-in keeps its session in
/// the store instead.
/// </summary>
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
        properties.Items[WebSessions.SelfContainedItem] = "1";
        properties.IssuedUtc = now;
        properties.ExpiresUtc = now + options.SessionLifetime;
        var identity = new ClaimsIdentity(claims.Select(c => new Claim(c.Claim, c.Value)), "Levee.Testing", LeveeClaims.Subject, null);
        var cookie = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, CookieAuthenticationDefaults.AuthenticationScheme);
        cookie.CookieManager.AppendResponseCookie(http, cookie.Cookie.Name!, cookie.TicketDataFormat.Protect(ticket), cookie.Cookie.Build(http));
        var cookies = SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]);
        return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
    }
}
