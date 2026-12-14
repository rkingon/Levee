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
    /// <summary>The way back's parameter carrying the proof.</summary>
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
    /// provider's authorization request: the proof covers every other parameter it carries, and lasts as long as a fresh sign-in.
    /// </summary>
    public static string Bind(HttpContext http, string returnUrl, string subject, string session)
    {
        var query = returnUrl.IndexOf('?', StringComparison.Ordinal);
        var path = query < 0 ? returnUrl : returnUrl[..query];
        if (!string.Equals(path, $"{http.Request.PathBase}/{IdentityEndpoints.Authorize}", StringComparison.OrdinalIgnoreCase))
        {
            return returnUrl;
        }
        var parameters = QueryHelpers.ParseQuery(query < 0 ? "" : returnUrl[query..]).Where(p => p.Key != Parameter).ToList();
        var until = Now(http) + Accounts.FreshFor;
        var proof = Protector(http).Protect(JsonSerializer.Serialize(new[] { subject, session, Digest(parameters), until.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        return path + QueryString.Create(parameters.Append(KeyValuePair.Create(Parameter, new StringValues(proof))));
    }

    /// <summary>Whether the request's proof names <paramref name="subject"/>'s sign-in <paramref name="session"/>, for this very request, in time.</summary>
    public static bool Holds(HttpContext http, string subject, string session, IEnumerable<KeyValuePair<string, StringValues>> request)
    {
        var parameters = request.ToList();
        if (parameters.FirstOrDefault(p => p.Key == Parameter).Value is not [{ } proof])
        {
            return false;
        }
        string[]? opened;
        try
        {
            opened = JsonSerializer.Deserialize<string[]>(Protector(http).Unprotect(proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return false;
        }
        return opened is [var proved, var provedSession, var digest, var until] && proved == subject && provedSession == session
            && digest == Digest(parameters.Where(p => p.Key != Parameter))
            && long.TryParse(until, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && DateTimeOffset.FromUnixTimeSeconds(seconds) > Now(http);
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
