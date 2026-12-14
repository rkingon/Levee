using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Levee.Identity;

/// <summary>
/// A guest's move as its browser carries it from the proof to the sign-in's last step: its id in the address the sign-in goes
/// on to (<see cref="Parameter"/>, into every return address it nests), its secret in a cookie of its own, so two tabs never
/// take each other's proof and ending one ends only it. Bound to where it ends (<see cref="DestinationOf"/>): the authorization
/// request as it was asked, a device's code, or the provider's page it returns to.
/// </summary>
internal sealed class GuestMoveFlow(IDataProtectionProvider protection)
{
    public const string Parameter = "levee_move";

    /// <summary>How many a browser carries at once: a proof isn't taken past it, so none waiting is pushed out.</summary>
    public const int Most = 16;

    private const string Prefix = ".Levee.Identity.Move.";

    private readonly IDataProtector _secrets = protection.CreateProtector("Levee.Identity.GuestMove");

    /// <summary>Whether this browser carries as many as it may: a proof waits until one is finished or closed.</summary>
    public static bool Full(HttpContext http) => http.Request.Cookies.Keys.Count(k => k.StartsWith(Prefix, StringComparison.Ordinal)) >= Most;

    /// <summary>The move this request names, if any.</summary>
    public static string? Named(HttpContext http) =>
        (http.Request.HasFormContentType && http.Request.Form.TryGetValue(Parameter, out var posted) ? posted : http.Request.Query[Parameter]) is [{ Length: > 0 } id]
            ? id
            : null;

    public void Keep(HttpContext http, string id, byte[] secret, DateTimeOffset until) =>
        http.Response.Cookies.Append(Name(id), _secrets.Protect(Convert.ToBase64String(secret)), Options(http, until));

    /// <summary>Whether this browser holds <paramref name="move"/>'s secret.</summary>
    public bool Holds(HttpContext http, GuestMove move)
    {
        if (move.SecretHash is null || !http.Request.Cookies.TryGetValue(Name(move.Id), out var sealedSecret) || sealedSecret is null)
        {
            return false;
        }
        try
        {
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Convert.FromBase64String(_secrets.Unprotect(sealedSecret))), move.SecretHash);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return false;
        }
    }

    /// <summary>The move's cookie gone: its sign-in ended, done or refused.</summary>
    public static void End(HttpContext http, string id) => http.Response.Cookies.Delete(Name(id), Options(http, null));

    /// <summary>
    /// <paramref name="url"/> naming the move, and so does every return address it nests, so whichever page it reaches last (an
    /// authorization request after the provider's own pages) still names it.
    /// </summary>
    public static string Carry(string url, string id, int depth = 0)
    {
        var at = url.IndexOf('?', StringComparison.Ordinal);
        if (at < 0)
        {
            return QueryHelpers.AddQueryString(url, Parameter, id);
        }
        var query = QueryHelpers.ParseQuery(url[at..]);
        if (depth < 4 && query.TryGetValue("returnUrl", out var next) && next is [{ Length: > 0 } inner])
        {
            query["returnUrl"] = Carry(inner, id, depth + 1);
        }
        query[Parameter] = id;
        return url[..at] + QueryString.Create(query.SelectMany(p => p.Value.Select(v => new KeyValuePair<string, string?>(p.Key, v))));
    }

    /// <summary>
    /// Where a sign-in going on to <paramref name="returnUrl"/> ends: the innermost authorization request, as its parameters
    /// read but the move's own (<c>authorize:</c>), a device's code (<c>device:</c>), or the provider's page or the app's
    /// (<c>local:</c>); null for a chain of the provider's pages longer than it's followed, or naming two returns, which the
    /// decision's client can't be read from either (<see cref="SignInDecisions.ClientOf"/>).
    /// </summary>
    public static string? DestinationOf(PathString pathBase, string returnUrl)
    {
        var (authorize, verify, pages) = (pathBase.Add("/" + IdentityEndpoints.Authorize).Value!, pathBase.Add("/" + IdentityEndpoints.Verify).Value!,
            pathBase.Add("/" + SignInPages.Area + "/Account/").Value!);
        var url = returnUrl;
        for (var depth = 0; depth < 4 && url.Length > 0; depth++)
        {
            var at = url.IndexOf('?', StringComparison.Ordinal);
            // As the endpoint reached reads it (a dot segment, a trailing slash), as the decision's client is found.
            var path = SignInDecisions.Reached(at < 0 ? url : url[..at]);
            var query = at < 0 ? [] : QueryHelpers.ParseQuery(url[at..]);
            if (string.Equals(path.TrimEnd('/'), authorize, StringComparison.OrdinalIgnoreCase))
            {
                return Authorize(query);
            }
            if (string.Equals(path.TrimEnd('/'), verify, StringComparison.OrdinalIgnoreCase) && query.TryGetValue("user_code", out var code) && code is [{ Length: > 0 } userCode])
            {
                return "device:" + userCode;
            }
            if (!path.StartsWith(pages, StringComparison.OrdinalIgnoreCase) || !query.TryGetValue("returnUrl", out var next) || next.Count == 0)
            {
                return "local:" + returnUrl;
            }
            if (next is not [{ Length: > 0 } inner])
            {
                return null;
            }
            url = inner;
        }
        return url.Length > 0 ? null : "local:" + returnUrl;
    }

    /// <summary>
    /// An authorization request's destination, as this request asks it: every parameter but the move's own and a consent's answer
    /// (which the request carries back with it), in order.
    /// </summary>
    public static string Authorize(IEnumerable<KeyValuePair<string, StringValues>> parameters)
    {
        var canonical = string.Join('\n', parameters
            .Where(p => p.Key is not (Parameter or "__RequestVerificationToken" or ThirdParty.ConsentField or ThirdParty.DecisionField or ThirdParty.PartitionField
                or ThirdParty.WordsField))
            .SelectMany(p => p.Value.Select(v => p.Key + "=" + v))
            .Order(StringComparer.Ordinal));
        return "authorize:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// The guest's session this browser presents: its Identity cookie's sign-in, read even where the cookie no longer signs anyone
    /// in (the guest's account gone with its move, or its session ended), since that's still the guest the browser holds.
    /// </summary>
    public static async Task<string?> PresentedAsync(HttpContext http)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return cookie.Properties?.Items.TryGetValue(Accounts.SignInId, out var session) == true && session is { Length: > 0 } ? session : RawSignIn.Of(http);
    }

    /// <summary>
    /// The move this request names for <paramref name="destination"/>, this browser holding its secret and still presenting the
    /// guest's sign-in it carried, and its person as they proved themselves (their stamp unmoved since, able to sign in): the
    /// caller a sign-in's last step acts for. One whose person no longer can is cancelled. Null for none.
    /// </summary>
    public async Task<(GuestMove Move, IdentityUser Person)?> CallerAsync(HttpContext http, string destination, CancellationToken ct, string? named = null)
    {
        if ((named ?? Named(http)) is not { } id)
        {
            return null;
        }
        var services = http.RequestServices;
        var store = services.GetRequiredService<GuestMoveStore>();
        if (await store.FindAsync(id, ct) is not { } move || !Holds(http, move) || move.Destination != destination || await PresentedAsync(http) != move.GuestSession)
        {
            return null;
        }
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        if (await users.FindByIdAsync(move.Member) is not { } person || await users.GetSecurityStampAsync(person) != move.MemberStamp
            || users.SupportsUserLockout && await users.IsLockedOutAsync(person) || !await services.GetRequiredService<SignInManager<IdentityUser>>().CanSignInAsync(person))
        {
            await store.CancelAsync(move.Id, ct);
            End(http, move.Id);
            return null;
        }
        return (move, person);
    }

    private static string Name(string id) => Prefix + id[..Math.Min(id.Length, 12)];

    private static CookieOptions Options(HttpContext http, DateTimeOffset? until) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = http.Request.PathBase.HasValue ? http.Request.PathBase.Value : "/",
        Expires = until,
        IsEssential = true,
    };
}

/// <summary>
/// The guest's sign-in an Identity cookie carried as this request presented it, kept as its principal is validated, whether or
/// not it still signs anyone in (its guest moved, its session ended): what a sign-out, a cookie written over it and a move's
/// last step read to know which guest session the browser holds.
/// </summary>
internal static class RawSignIn
{
    private static readonly object Key = new();

    public static void Keep(HttpContext http, string subject, string session) => http.Items[Key] = (subject, session);

    public static (string Subject, string Session)? Guest(HttpContext http) =>
        http.Items.TryGetValue(Key, out var kept) && kept is (string subject, string session) ? (subject, session) : null;

    public static string? Of(HttpContext http) => Guest(http)?.Session;
}
