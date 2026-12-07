using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// An external login no account holds, which this browser chose to add to an account it has: first the login alone, then,
/// once that browser signs into an account that was there before, bound to that account and that sign-in, so only an explicit
/// confirmation by it adds the login. Kept in a cookie of the browser, protected and short-lived; any other sign-in ends it.
/// </summary>
internal sealed record PendingLogin(string Provider, string Key, string Display, string? Account, Guid Nonce, string ReturnUrl,
    string? Subject = null, string? SignIn = null)
{
    private const string Cookie = ".Levee.Identity.Link";

    /// <summary>Marks a request whose sign-in just bound the pending login, so it goes on to the confirmation.</summary>
    public const string Bound = "levee.link.bound";

    private static readonly TimeSpan Lifetime = SignInCodeStore.Lifetime + TimeSpan.FromMinutes(5);

    private static ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.PendingLogin").ToTimeLimitedDataProtector();

    public void Keep(HttpContext http) =>
        http.Response.Cookies.Append(Cookie, Protector(http).Protect(JsonSerializer.Serialize(this), Lifetime), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/Identity",
            MaxAge = Lifetime,
        });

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

    public static void End(HttpContext http) => http.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/Identity" });
}
