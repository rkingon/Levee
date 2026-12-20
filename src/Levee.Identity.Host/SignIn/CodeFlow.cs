using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// A code on its way (or, from an authenticator, asked for): which channel and address, what it proves, the challenge it's bound to, the account a password
/// already proved (a second factor) or a registration holds, and where to go after. Kept in a cookie of the browser that
/// asked, protected and short-lived, so the code is redeemed only where it was asked for: one cookie per flow, named by its
/// challenge, which the page carries (<see cref="Field"/>), so another tab's code never replaces this one's flow.
/// </summary>
internal sealed record CodeFlow(CodeChannel Channel, string Address, CodePurpose Purpose, Guid Challenge, string ReturnUrl,
    string? Pending = null, string? Stamp = null)
{
    /// <summary>When it was kept: a page naming no flow goes on with the browser's latest.</summary>
    public DateTimeOffset? Kept { get; init; }

    /// <summary>For a code the account's token provider makes (<see cref="CodeChannel.Authenticator"/>), that provider's name.</summary>
    public string? Provider { get; init; }

    private const string Cookie = ".Levee.Identity.Code";

    /// <summary>The field, and the query's parameter, naming the flow a page goes on with.</summary>
    public const string Field = "flow";

    private string Name => Cookie + "." + Challenge.ToString("N");

    // Not 0.14's purpose: a flow it began, whose verifier signed a registration in with no guest, opens as none.
    private const string Sealing = "Levee.Identity.CodeFlow.Merging";

    private static ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(Sealing).ToTimeLimitedDataProtector();

    public void Keep(HttpContext http)
    {
        var sealedFlow = Protector(http).Protect(JsonSerializer.Serialize(this with { Kept = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() }),
            SignInCodeStore.Lifetime + TimeSpan.FromMinutes(5));
        http.Response.Cookies.Append(Name, sealedFlow, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = SignInPages.CookiePath(http),
            MaxAge = SignInCodeStore.Lifetime + TimeSpan.FromMinutes(5),
        });
    }

    /// <summary>
    /// The flow this request names (<see cref="Field"/>), or, naming none, the latest the browser holds, unless
    /// <paramref name="named"/>: then only one it names.
    /// </summary>
    public static CodeFlow? Read(HttpContext http, bool named = false)
    {
        var asked = (http.Request.HasFormContentType && http.Request.Form.TryGetValue(Field, out var posted) ? posted : http.Request.Query[Field]) is [{ Length: > 0 } flow]
            && Guid.TryParse(flow, out var challenge) ? Cookie + "." + challenge.ToString("N") : null;
        if (named && asked is null)
        {
            return null;
        }
        return http.Request.Cookies.Where(c => asked is null ? c.Key.StartsWith(Cookie + ".", StringComparison.Ordinal) : c.Key == asked)
            .Select(c => Open(http, c.Value)).OfType<CodeFlow>().MaxBy(f => f.Kept);
    }

    private static CodeFlow? Open(HttpContext http, string? kept)
    {
        if (string.IsNullOrEmpty(kept))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<CodeFlow>(Protector(http).Unprotect(kept));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>This flow ended: its sign-in made, or the browser starting over.</summary>
    public void End(HttpContext http) => http.Response.Cookies.Delete(Name, new CookieOptions { Path = SignInPages.CookiePath(http) });

    /// <summary>Every flow this browser holds ended (a sign-out).</summary>
    public static void EndAll(HttpContext http)
    {
        foreach (var name in http.Request.Cookies.Keys.Where(k => k.StartsWith(Cookie + ".", StringComparison.Ordinal) || k == Cookie))
        {
            http.Response.Cookies.Delete(name, new CookieOptions { Path = SignInPages.CookiePath(http) });
        }
    }
}

/// <summary>An address as a person types it, made the one form Levee keeps it in, or null when it isn't one.</summary>
internal static class Addresses
{
    public static string? Normalize(CodeChannel channel, string? typed)
    {
        if (channel == CodeChannel.Email)
        {
            // One form per mailbox, so its quota, its live code and a promotion's reservation are one, however it's typed.
            return Levee.Addresses.Email(typed);
        }
        var text = typed?.Trim() ?? "";
        var digits = new string([.. text.Where(char.IsAsciiDigit)]);
        return text.StartsWith('+') && digits.Length is >= 8 and <= 15 ? "+" + digits : null;
    }

    /// <summary>
    /// An address no person typed into a field of its kind (a client's hint, a Tool's seed, a platform's lookup), its kind read
    /// once from its form (an <c>@</c> makes it an email), and kept as sign-in keeps it: null when it's neither. A phone number
    /// is only <c>+</c>, digits and the punctuation people write one with, where the Code page's field takes any text around them.
    /// </summary>
    public static (CodeChannel Channel, string Address)? Classify(string? typed) => Levee.Addresses.SignIn(typed) switch
    {
        (AddressKind.Email, var email) => (CodeChannel.Email, email),
        (AddressKind.Phone, var phone) => (CodeChannel.Sms, phone),
        _ => null,
    };

    /// <summary>
    /// A root-relative return URL, or the root: never another site's, and never one ASP.NET's <c>IsLocalUrl</c> refuses, so
    /// <c>LocalRedirect</c> takes whatever this answers: a browser drops a tab or a newline from a URL, so <c>/</c>, a tab, <c>/</c>
    /// is <c>//</c>, another host. <c>~/</c> is the app's root to ASP.NET alone, never to the browser a link is written for.
    /// </summary>
    public static string Local(string? returnUrl) =>
        returnUrl is ['/', ..] url && (url.Length == 1 || url[1] is not ('/' or '\\')) && !url.AsSpan().ContainsAnyInRange('\0', '\u001F')
            && !url.AsSpan().ContainsAnyInRange('\u007F', '\u009F')
            ? url
            : "/";

    /// <summary>
    /// As <see cref="Local(string?)"/>, held to the provider's own mount: a return outside it (a web's beside it on the same
    /// origin, the origin's root) is the mount's root instead, so the provider never sends a browser out of its own pages.
    /// </summary>
    public static string Local(HttpContext http, string? returnUrl)
    {
        var mount = http.Request.PathBase;
        var root = mount.HasValue ? mount.ToUriComponent() + "/" : "/";
        var local = Local(returnUrl);
        if (!mount.HasValue)
        {
            return local;
        }
        var end = local.IndexOfAny(['?', '#']);
        var path = PathString.FromUriComponent(end < 0 ? local : local[..end]);
        // A browser resolves a dot segment, and reads \ as /, before it asks: /auth/../app and /auth\..\app are /app. The mount is
        // compared as the proxy forwarded it, exactly, since the proxy's own match may be case-sensitive; and the path goes on
        // written from what it decodes to, so a spelling the browser keeps (%61uth) and a proxy matches literally can't leave it;
        // one that still decodes further (%252e%252e) is a dot segment to the browser.
        return path.StartsWithSegments(mount, StringComparison.Ordinal) && path.Value!.IndexOfAny(['\\', '%']) < 0
            && !path.Value.Split('/').Any(s => s is "." or "..") ? path.ToUriComponent() + (end < 0 ? "" : local[end..]) : root;
    }
}
