using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// The provider's check of a person's cookie against their account's stamp writes no cookie, either way: a request sent with
/// one person's cookie and answered after another person signed in on that browser leaves that sign-in as it is.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A person's provider cookie as a sign-in wrote it at <paramref name="issued"/>, for <paramref name="subject"/>'s stamp now.</summary>
    private static async Task<string> PersonCookieAsync(WebApplication host, string subject, DateTimeOffset issued)
    {
        using var scope = host.Services.CreateScope();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext = http;
        var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties
        {
            IsPersistent = true, IssuedUtc = issued, ExpiresUtc = issued + TimeSpan.FromDays(14),
        };
        await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().SignInAsync(
            (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(subject))!, properties, "otp");
        return string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()])
            .Select(c => $"{c.Name}={c.Value}"));
    }

    /// <summary>
    /// Ada's cookie, past half its life (so it's due its renewal) and its stamp moved since (a password reset, signed out
    /// everywhere), sent before Bea signed in on that browser and answered after.
    /// </summary>
    [Fact]
    public async Task A_cookie_whose_stamp_moved_answered_after_another_sign_in_signs_no_one_in_and_writes_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var ada = await SubjectOfAsync(Client(app), await CodeSignInAsync(Client(app), Address()));
        var stale = await PersonCookieAsync(app, ada, DateTimeOffset.UtcNow.AddDays(-10));
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(ada))!);
        }
        using var http = Client(app);
        var bea = await SubjectOfAsync(http, await CodeSignInAsync(http, Address()));

        using var late = await SentEarlierAsync(app, http, stale, new HttpRequestMessage(HttpMethod.Get, Authorization.New().Url));
        var next = Authorization.New();
        using var asked = await http.GetAsync(next.Url, Ct);

        Assert.Equal("/Identity/Account/Login", At(late).AbsolutePath);
        Assert.False(WritesIdentitysCookie(late));
        Assert.Equal(bea, await SubjectOfAsync(http, await RedeemAsync(http, next, asked)));
    }

    /// <summary>Ada's cookie, its stamp still good and past half its life, sent before Bea signed in on that browser and answered after.</summary>
    [Fact]
    public async Task A_cookie_whose_stamp_holds_answered_after_another_sign_in_isnt_written_back_over_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var ada = await SubjectOfAsync(Client(app), await CodeSignInAsync(Client(app), Address()));
        var asAda = await PersonCookieAsync(app, ada, DateTimeOffset.UtcNow.AddDays(-10));
        using var http = Client(app);
        var bea = await SubjectOfAsync(http, await CodeSignInAsync(http, Address()));

        // A request of Ada's tab, sent before Bea signed in on another, answered after: Ada's code, and nothing else.
        var hers = Authorization.New();
        using var late = await SentEarlierAsync(app, http, asAda, new HttpRequestMessage(HttpMethod.Get, hers.Url));
        var next = Authorization.New();
        using var asked = await http.GetAsync(next.Url, Ct);

        Assert.Equal(ada, await SubjectOfAsync(http, await RedeemAsync(http, hers, late)));
        Assert.False(WritesIdentitysCookie(late));
        Assert.Equal(bea, await SubjectOfAsync(http, await RedeemAsync(http, next, asked)));
    }

    /// <summary>The app's own hook on a good stamp's principal has the last word, as under Identity's check: here, no one.</summary>
    [Fact]
    public async Task A_cookie_the_apps_refreshing_hook_turns_away_signs_no_one_in_and_writes_nothing()
    {
        var db = await DatabaseAsync();
        var turnedAway = false;
        await using var app = await HostAsync(db, Codes, services: s => s.Configure<SecurityStampValidatorOptions>(o => o.OnRefreshingPrincipal = refreshing =>
        {
            refreshing.NewPrincipal = Volatile.Read(ref turnedAway) ? null : refreshing.NewPrincipal;
            return Task.CompletedTask;
        }));
        using var http = Client(app);
        await CodeSignInAsync(http, Address());
        Volatile.Write(ref turnedAway, true);

        using var asked = await http.GetAsync(Authorization.New().Url, Ct);

        Assert.Equal("/Identity/Account/Login", At(asked).AbsolutePath);
        Assert.False(WritesIdentitysCookie(asked));
    }
}
