using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Levee.Identity;

/// <summary>
/// A sign-in on the provider's pages bound to the authorization request that sent the browser to them: the request's way back
/// carries who signed in, which sign-in, and the request it answers, protected, so the request goes on for that sign-in alone,
/// never for whichever cookie the browser presents by then (another tab's sign-in, made meanwhile).
/// </summary>
internal static class LoginProofs
{
    public const string Parameter = "levee_proved";

    /// <summary>Set on the way back of a request that asked for a fresh login (<c>prompt=login</c>): it goes on only once proved.</summary>
    public const string Demanded = "levee_login";

    /// <summary>The code's and its access token's claim: the person signed in for this very authorization request.</summary>
    public const string Claim = "levee_login_here";

    private static readonly object Proving = new();

    /// <summary>The sign-in this request just wrote the cookie of, which its way back is bound to.</summary>
    public static void Note(HttpContext http, string subject, string session) => http.Items[Proving] = (subject, session);

    /// <summary><paramref name="returnUrl"/> bound to the sign-in this request wrote, where it's an authorization request's way back.</summary>
    public static string Bind(HttpContext http, string returnUrl) =>
        http.Items[Proving] is (string subject, string session) ? Bind(http, returnUrl, subject, session) : returnUrl;

    /// <summary>
    /// <paramref name="returnUrl"/> bound to <paramref name="subject"/>'s sign-in <paramref name="session"/>, where it's this
    /// provider's authorization request, or a registration's offer of a passkey: the proof covers every other parameter the
    /// request carries (the offer's, where it goes on to), and lasts as long as a fresh sign-in.
    /// </summary>
    public static string Bind(HttpContext http, string returnUrl, string subject, string session)
    {
        if (Bound(http, returnUrl, subject, session) is { } bound)
        {
            return bound;
        }
        var (path, parameters) = Split(returnUrl);
        // The offer is the registration page's one wrapper around where it goes on to, made while passkeys are declared; the
        // person's own passkeys page, signed in to from it, is that page still.
        if (!SignInPages.IsRouted(nameof(LeveeIdentityPages.Passkeys), http.RequestServices.GetRequiredService<SignInMethods>(), thirdParty: false)
            || !SignInPages.Is(path, http.Request.PathBase.Add(SignInPages.Of(http).Page(nameof(LeveeIdentityPages.Passkeys))))
            || !parameters.Any(p => string.Equals(p.Key, "add", StringComparison.OrdinalIgnoreCase) && bool.TryParse(p.Value, out var add) && add)
            || parameters.Where(p => string.Equals(p.Key, "returnUrl", StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Value).ToList() is not [{ Length: > 0 } onward])
        {
            return returnUrl;
        }
        onward = Bound(http, onward, subject, session) ?? onward;
        return path + QueryString.Create([KeyValuePair.Create("add", new StringValues("True")), KeyValuePair.Create("returnUrl", new StringValues(onward)),
            KeyValuePair.Create(Parameter, new StringValues(Prove(http, subject, session, Offer(onward))))]);
    }

    /// <summary>Whether <paramref name="proof"/> names <paramref name="subject"/>'s sign-in <paramref name="session"/> for the passkey offer going on to <paramref name="returnUrl"/>, in time.</summary>
    public static bool OfferHolds(HttpContext http, string subject, string session, string returnUrl, string proof) =>
        Holds(http, subject, session, [.. Offer(returnUrl), KeyValuePair.Create(Parameter, new StringValues(proof))]);

    private static KeyValuePair<string, StringValues>[] Offer(string returnUrl) => [KeyValuePair.Create("offer", new StringValues(returnUrl))];

    /// <summary><paramref name="returnUrl"/> bound to the sign-in where it's this provider's authorization request; null otherwise.</summary>
    private static string? Bound(HttpContext http, string returnUrl, string subject, string session)
    {
        var (path, parameters) = Split(returnUrl);
        if (!SignInPages.Is(path, http.Request.PathBase.Add(IdentityEndpoints.Paths(http).Authorize)))
        {
            return null;
        }
        parameters = [.. parameters.Where(p => p.Key != Parameter)];
        return path + QueryString.Create(parameters.Append(KeyValuePair.Create(Parameter, new StringValues(Prove(http, subject, session, parameters)))));
    }

    private static string Prove(HttpContext http, string subject, string session, IEnumerable<KeyValuePair<string, StringValues>> parameters)
    {
        var until = Now(http) + Accounts.FreshFor;
        return Protector(http).Protect(JsonSerializer.Serialize(new[]
        {
            subject, session, Digest(parameters), until.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), Guid.NewGuid().ToString("N"),
        }));
    }

    private static (string Path, List<KeyValuePair<string, StringValues>> Parameters) Split(string address)
    {
        var query = address.IndexOf('?', StringComparison.Ordinal);
        return (query < 0 ? address : address[..query], QueryHelpers.ParseQuery(query < 0 ? "" : address[query..]).ToList());
    }

    /// <summary>Whether the request's proof names <paramref name="subject"/>'s sign-in <paramref name="session"/>, for this very request, in time.</summary>
    public static bool Holds(HttpContext http, string subject, string session, IEnumerable<KeyValuePair<string, StringValues>> request) =>
        Attempt(http, subject, session, request) is not null;

    /// <summary>
    /// The attempt the request's proof was made for, where it <see cref="Holds"/>: read from inside the protected proof, so every
    /// spelling of the same proof names the same attempt. Null where it doesn't hold.
    /// </summary>
    public static Guid? Attempt(HttpContext http, string subject, string session, IEnumerable<KeyValuePair<string, StringValues>> request)
    {
        var parameters = request.ToList();
        if (parameters.FirstOrDefault(p => p.Key == Parameter).Value is not [{ } proof])
        {
            return null;
        }
        string[]? opened;
        try
        {
            opened = JsonSerializer.Deserialize<string[]>(Protector(http).Unprotect(proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
        return opened is [var proved, var provedSession, var digest, var until, var attempt] && proved == subject && provedSession == session
            && digest == Digest(parameters.Where(p => p.Key != Parameter))
            && long.TryParse(until, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && DateTimeOffset.FromUnixTimeSeconds(seconds) > Now(http) && Guid.TryParseExact(attempt, "N", out var made)
            ? made : null;
    }

    private static string Digest(IEnumerable<KeyValuePair<string, StringValues>> parameters)
    {
        // Each name and value length-prefixed: no two sets of parameters read as the same text.
        var text = new StringBuilder();
        foreach (var (key, values) in parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var value in values)
            {
                text.Append(key.Length).Append(':').Append(key).Append((value ?? "").Length).Append(':').Append(value);
            }
        }
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static DateTimeOffset Now(HttpContext http) => (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static IDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.LoginProof");
}
