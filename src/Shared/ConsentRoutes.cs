using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Levee;

/// <summary>
/// A user's consent at a vendor, as the browser takes it there and back, for a web (over <c>LeveeClient</c>) and a Host part
/// (over the dispatcher) alike: the begin's POST, its antiforgery token checked, sent on to the vendor with a cookie of the
/// attempt's own that binds this browser to it; the callback, its state compared with that cookie's in constant time before
/// anything is sent, on the path the attempt named, and the browser sent back to a local address beneath the mount alone.
/// A refusal a browser reads is the app's page (<see cref="ConsentRefusedState"/>), where it named one.
/// </summary>
internal static partial class ConsentRoutes
{
    private const string Purpose = "Levee.Consent.v1";

    /// <summary>A form whose token no longer holds: Levee can't show the app's page again, and a reload of this answer would post the same token.</summary>
    public const string Expired = "This form expired. Go back to the page it was on, reload it, and connect again.";

    public const string SignIn = "Sign in to connect it.";

    /// <summary>
    /// The begin: a POST whose antiforgery token holds, the begin operation sent, and the browser sent on to the vendor. With
    /// <paramref name="scheme"/>, the session it acts for is that scheme's, and the token is checked for it.
    /// </summary>
    public static async Task<IResult> BeginAsync(HttpContext http, string? returnUrl, Func<Task<Result<OAuthConsentRequest>>> begin, string? scheme = null)
    {
        if (!HttpMethods.IsPost(http.Request.Method))
        {
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }
        var back = MountedAddress.Local(returnUrl, http.Request);
        var antiforgery = http.RequestServices.GetService<IAntiforgery>()
            ?? throw new InvalidOperationException("A consent is begun by a form's POST, its antiforgery token checked, and no antiforgery is registered here. "
                + "Fix: register it where the Host composes, services.AddAntiforgery(), and render its token in the form that begins.");
        if (scheme is not null)
        {
            // A token is good for the user it was rendered for: the session's, never the default scheme's (a bearer token's) caller.
            if ((await http.AuthenticateAsync(scheme)).Principal is not { } session)
            {
                return Refused(http, StatusCodes.Status401Unauthorized, SignIn, ConsentRefusal.SignInRequired, back);
            }
            http.User = session;
        }
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException e)
        {
            FormRefused(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Consent"), $"{http.Request.PathBase}{http.Request.Path}", e.Message, Trace(http));
            return Refused(http, StatusCodes.Status400BadRequest, Expired, ConsentRefusal.FormExpired, back);
        }
        var begun = await begin();
        if (!begun.IsSuccess)
        {
            return Refused(http, ProblemView.StatusOf(begun.Error.Code, begun.Error.Kind), "The connection couldn't be begun.",
                Why(begun.Error, ConsentRefusal.NotBegun), back);
        }
        var request = begun.Value;
        var state = new Correlation(request.State, request.Scope, request.Callback.AbsolutePath, back);
        http.Response.Cookies.Append(Name(http, request.State), Protector(http).Protect(JsonSerializer.Serialize(state), request.Until), Options(http, request.Callback.AbsolutePath, request.Until));
        return Results.Redirect(request.Authorize.AbsoluteUri);
    }

    /// <summary>
    /// The callback: refused, before anything is sent and with the cookie kept, unless it carries one state and one code or error,
    /// on the path its attempt named, for the attempt this browser began; then the finish sent, and the browser sent back.
    /// </summary>
    public static async Task<IResult> CallbackAsync(HttpContext http, Func<OAuthConsentCallback, Task<Result<Unit>>> finish)
    {
        var query = http.Request.Query;
        var code = One(query["code"]);
        if (One(query["state"]) is not { } state || query["code"].Count + query["error"].Count != 1 || (code is null && One(query["error"]) is null)
            || Opened(http, state) is not { } correlation
            || !string.Equals(correlation.Callback, $"{http.Request.PathBase}{http.Request.Path}", StringComparison.Ordinal)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(correlation.State)))
        {
            return Refused(http, StatusCodes.Status400BadRequest, "The connection didn't finish: this browser began no such consent, or it ended. Begin again.",
                ConsentRefusal.NotThisBrowsers, MountedAddress.Local(null, http.Request));
        }
        if (code is null)
        {
            // The vendor's answer for this attempt (access_denied, a person who said no): nothing to finish.
            Forget(http, correlation);
            return Results.Redirect(MountedAddress.Local(correlation.Return, http.Request));
        }
        var finished = await finish(new OAuthConsentCallback(correlation.Scope, state, code));
        // Kept where the same link may finish yet (a key ring or a store that didn't answer): the store takes an attempt once,
        // so a retry of one already spent is answered unknown, and forgets it then.
        if (finished.IsSuccess || !Retryable(finished.Error))
        {
            Forget(http, correlation);
        }
        if (finished.IsSuccess)
        {
            return Results.Redirect(MountedAddress.Local(correlation.Return, http.Request));
        }
        var retryable = Retryable(finished.Error);
        return Refused(http, ProblemView.StatusOf(finished.Error.Code, finished.Error.Kind), retryable
                ? "The connection may not have finished. Try the same link again in a moment."
                : "The connection didn't finish. Begin again.",
            Why(finished.Error, ConsentRefusal.NotFinished), MountedAddress.Local(correlation.Return, http.Request), retryable);
    }

    private static ConsentRefusal Why(Error error, ConsentRefusal otherwise) => error.Kind is ErrorKind.Unauthenticated ? ConsentRefusal.SignInRequired : otherwise;

    private static bool Retryable(Error error) => error.Code is LeveeErrors.ProviderCredentialUnavailable or LeveeErrors.StoreUnavailable;

    private static string? One(StringValues values) => values.Count == 1 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    /// <summary>What the cookie binds: the attempt's state, the scope its finish is sent in, the callback's path and where the browser goes after.</summary>
    private sealed record Correlation(string State, string Scope, string Callback, string Return);

    private static Correlation? Opened(HttpContext http, string state)
    {
        if (http.Request.Cookies[Name(http, state)] is not { Length: > 0 } cookie)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<Correlation>(Protector(http).Unprotect(cookie));
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static void Forget(HttpContext http, Correlation correlation) =>
        http.Response.Cookies.Delete(Name(http, correlation.State), Options(http, correlation.Callback, until: null));

    // __Secure- over https, so no http page of the site can set it; a plain name in Development over http, where a browser drops a Secure cookie.
    // Named by its attempt's state, so a second consent in this browser doesn't displace the first; a digest, so a callback's
    // state of any length names a cookie of one length.
    private static string Name(HttpContext http, string state) =>
        $"{(http.Request.IsHttps ? "__Secure-Levee.Consent" : ".Levee.Consent")}.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state)).AsSpan(0, 16))}";

    // Sent only to the callback's path, so two providers' attempts never meet; Lax, since the vendor's return is a top-level navigation.
    private static CookieOptions Options(HttpContext http, string path, DateTimeOffset? until) => new()
    {
        HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = path, Expires = until, IsEssential = true,
    };

    private static ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose).ToTimeLimitedDataProtector();

    /// <summary>The app's page for a consent's refusal, where it named one; null answers a browser with the plain text too.</summary>
    private static partial Type? RefusedPage(HttpContext http);

    private static Refusal Refused(HttpContext http, int status, string message, ConsentRefusal refusal, string back, bool retryable = false) =>
        new Refusal(status, message, new ConsentRefusedState(refusal, back, retryable, Trace(http)));

    /// <summary>
    /// The app's page to a browser that asks for one, else the plain text: a script's caller keeps the status and words it had.
    /// </summary>
    private sealed class Refusal(int status, string message, ConsentRefusedState state) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            // A callback's address carries its code and state: no link or asset of the page sends it on.
            httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (RefusedPage(httpContext) is { } page
                && httpContext.Request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && a.Quality is not 0))
            {
                // Links alone: a callback is a navigation from the vendor's site, which carries no Strict antiforgery cookie to replace.
                return LeveePages.RenderAsync(httpContext, page, state, status, linksAlone: true);
            }
            return Results.Text($"{message} (trace {state.TraceId})", "text/plain", Encoding.UTF8, status).ExecuteAsync(httpContext);
        }
    }

    private static string Trace(HttpContext http) => System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier;

    [LoggerMessage(LogLevel.Warning, EventName = "ConsentFormRefused",
        Message = "A consent's begin at {Path} was refused, nothing begun: its form's antiforgery token didn't hold ({Reason}) (trace {Trace}). "
            + "A token holds only for the user it was rendered for. Fix: render the begin's form on a page that requires the session the begin acts for "
            + "(in a Host, RequireAuthorization naming LeveeIdentitySession.Scheme), after that sign-in.")]
    private static partial void FormRefused(ILogger logger, string path, string reason, string trace);
}
