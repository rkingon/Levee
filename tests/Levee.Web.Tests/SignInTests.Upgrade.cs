using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

public sealed partial class SignInTests
{
    /// <summary>
    /// A session 0.14 kept whole in its cookie, as its sign-in stamped it: sealed under the web's key ring, its tokens in it, and
    /// nothing marking it a test's.
    /// </summary>
    private string WholeSession()
    {
        var options = _web!.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var signIn = _web.Services.GetRequiredService<LeveeSignInOptions>();
        var now = _time.GetUtcNow();
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now + signIn.SessionLifetime };
        LeveeSignIn.Begin(properties, now, signIn);
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "the-callers-token" },
            new AuthenticationToken { Name = "refresh_token", Value = "the-callers-refresh" },
        ]);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada"), new Claim("levee_caller", "person")], "OpenIdConnect")),
            properties, CookieAuthenticationDefaults.AuthenticationScheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    [Fact]
    public async Task A_0_14_session_whole_in_its_cookie_is_no_ones_its_cookie_deleted_and_nothing_kept_for_it()
    {
        await WebAsync();
        var whole = WholeSession();
        var wrote = 0;
        _sessions!.BeforeWrite = () =>
        {
            Interlocked.Increment(ref wrote);
            return Task.CompletedTask;
        };

        using var answer = await SendAsync("/me", whole);

        // Asked to sign in, as anyone with no session is.
        Assert.Equal(HttpStatusCode.Found, answer.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize?", answer.Headers.Location!.ToString(), StringComparison.Ordinal);
        var written = SetCookieHeaderValue.ParseList([.. answer.Headers.TryGetValues("Set-Cookie", out var set) ? set : []]);
        Assert.Contains(written, c => c.Name.Value == whole[..whole.IndexOf('=', StringComparison.Ordinal)] && c.Expires < DateTimeOffset.UtcNow);
        Assert.DoesNotContain(written, c => c.Name.Value!.StartsWith(".Levee.Session.", StringComparison.Ordinal) && c.Value.Length > 0);
        Assert.Equal(0, wrote);
    }
}
