using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// An external login no account holds, which this browser chose to add to an account it has: first the login alone, then,
/// once that browser signs into an account that was there before, bound to that account and that sign-in, so only an explicit
/// confirmation by it adds the login. Kept in a cookie of the browser, protected and short-lived; any other sign-in ends it.
/// <see cref="Answer"/> is the provider's answer at the callback, kept with the login once it's added; <see cref="Authority"/>
/// the issuer a supplied scheme's sign-in was sent to, which the scheme must still answer when the login is added;
/// <see cref="Address"/> the email a supplied scheme's provider said, judged before the login is provisioned.
/// </summary>
internal sealed record PendingLogin(string Provider, string Key, string Display, string? Account, Guid Nonce, string ReturnUrl,
    string? Subject = null, string? SignIn = null, string? Evidence = null, LoginAnswer? Answer = null, string? Authority = null, string? Address = null,
    // Left out where it's none, so a login held before invite-only fits the cookie it always fit.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Vouched = null)
{
    private const string Cookie = ".Levee.Identity.Link";

    /// <summary>Marks a request whose sign-in just bound the pending login, so it goes on to the confirmation.</summary>
    public const string Bound = "levee.link.bound";

    private static readonly TimeSpan Lifetime = SignInCodeStore.Lifetime + TimeSpan.FromMinutes(5);

    private static ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.PendingLogin").ToTimeLimitedDataProtector();

    /// <summary>What a browser keeps of one cookie, its name and attributes aside.</summary>
    private const int MostBytes = 4000;

    /// <summary>Kept, or false and nothing written where it wouldn't fit one cookie (a long return address, a provider's many claims).</summary>
    public bool Keep(HttpContext http)
    {
        var kept = Protector(http).Protect(JsonSerializer.Serialize(this), Lifetime);
        // Room kept for binding it to an account and a sign-in later, so a pending login taken in is never lost there.
        var bound = Subject is null ? Protector(http).Protect(JsonSerializer.Serialize(this with { Subject = Guid.Empty.ToString(), SignIn = Guid.Empty.ToString("N") }), Lifetime) : kept;
        if (bound.Length > MostBytes)
        {
            return false;
        }
        http.Response.Cookies.Append(Cookie, kept, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = SignInPages.CookiePath(http),
            MaxAge = Lifetime,
        });
        return true;
    }

    public static PendingLogin? Read(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(Cookie, out var kept) || string.IsNullOrEmpty(kept))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<PendingLogin>(Protector(http).Unprotect(kept));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }

    public static void End(HttpContext http) => http.Response.Cookies.Delete(Cookie, new CookieOptions { Path = SignInPages.CookiePath(http) });
}
