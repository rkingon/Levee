using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Levee;

/// <summary>
/// A user's consent at a vendor, as the browser takes it there and back, for a web (over <c>LeveeClient</c>) and a Host part
/// (over the dispatcher) alike: the form's page, its token for the session; the begin's POST, that token checked, sent on to
/// the vendor with a cookie of the attempt's own that binds this browser to it; the callback, its state compared with that
/// cookie's in constant time before anything is sent, on the path the attempt named, and the browser sent back to a local
/// address beneath the mount alone.
/// A refusal a browser reads is the app's page (<see cref="ConsentRefusedState"/>), where it named one.
/// </summary>
internal static partial class ConsentRoutes
{
    private const string Purpose = "Levee.Consent.v1";

    /// <summary>A form whose token no longer holds: Levee can't show the app's page again, and a reload of this answer would post the same token.</summary>
    public const string Expired = "This form expired. Go back to the page it was on, reload it, and connect again.";

    public const string SignIn = "Sign in to connect it.";

    /// <summary>
    /// The query name the form's page takes its same-site step under: reserved, so the app's own query (a <c>step</c> its begin
    /// binds) goes on as it came.
    /// </summary>
    public const string StepMarker = "levee-consent-step";

    /// <summary>
    /// The form's page, for the session the begin acts for: its token rendered for that session, its action this page's own
    /// address. A browser that came without its antiforgery cookie (from another site, which never sends the Strict cookie)
    /// takes one same-site step first, proven by a nonce in a Strict cookie of its own, so a cookie it holds is never
    /// replaced and one it doesn't hold is given its first; a step that didn't hold is the page with a link to take it.
    /// </summary>
    public static async Task FormAsync(HttpContext http, IConsentSide side, Type? page)
    {
        var request = http.Request;
        var address = Address(request);
        if (MountedAddress.Beneath(address, request) != address)
        {
            await Results.Text("This address isn't a page of the app's.", "text/plain", Encoding.UTF8, StatusCodes.Status400BadRequest).ExecuteAsync(http);
            return;
        }
        if (await side.SessionAsync(http) is not { } session)
        {
            await side.ChallengeAsync(http);
            return;
        }
        // The token is minted for whoever the request's user is: the session's, never another scheme's merged in. One the Host
        // minted earlier in the request (its middleware's, for the user its policy merged) is another's: minted again, of the
        // browser's own cookie.
        http.User = session;
        Unminted(http);
        if (http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name is { } name && !request.Cookies.ContainsKey(name))
        {
            var step = One(request.Query[StepMarker]);
            var stepCookie = StepName(request);
            var taken = step is not null && request.Cookies.TryGetValue(stepCookie, out var nonce) && nonce is not null
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(nonce), Encoding.UTF8.GetBytes(step));
            var path = request.PathBase.HasValue ? request.PathBase.Value : "/";
            if (!taken)
            {
                // Neither the step nor its link is a form: the cookie the browser holds is kept, whatever minted one before.
                LeveePages.KeepAntiforgeryCookie(http);
                var fresh = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                http.Response.Cookies.Append(stepCookie, fresh, new CookieOptions
                {
                    HttpOnly = true, Secure = request.IsHttps, SameSite = SameSiteMode.Strict, Path = path, MaxAge = TimeSpan.FromMinutes(1), IsEssential = true,
                });
                var again = $"{address}{(address.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{StepMarker}={fresh}";
                // Never taken by itself once it didn't hold: a browser that keeps no cookie would refresh forever.
                if (step is not null)
                {
                    await RenderFormAsync(http, page, new ConsentFormState(connect: null, again));
                    return;
                }
                http.Response.ContentType = "text/html; charset=utf-8";
                http.Response.Headers.CacheControl = "no-store";
                await http.Response.WriteAsync($"""
                    <!DOCTYPE html>
                    <html lang="en"><head><meta charset="utf-8" /><meta http-equiv="refresh" content="0;url={WebUtility.HtmlEncode(again)}" /><title></title></head><body></body></html>
                    """, http.RequestAborted);
                return;
            }
            http.Response.Cookies.Delete(stepCookie, new CookieOptions { HttpOnly = true, Secure = request.IsHttps, SameSite = SameSiteMode.Strict, Path = path });
        }
        await RenderFormAsync(http, page, new ConsentFormState(PostTarget.Form(http, address, []), @continue: null));
    }

    /// <summary>
    /// Forgets the request token minted for this request so far, so the next is minted for the request's user as it is now; the
    /// cookie token it was paired with, read or newly issued, is kept, so no second cookie is issued. ASP.NET Core keeps both in
    /// a feature of its own, which it names nowhere public.
    /// </summary>
    private static void Unminted(HttpContext http)
    {
        if (typeof(IAntiforgery).Assembly.GetType("Microsoft.AspNetCore.Antiforgery.IAntiforgeryFeature") is { } minted && http.Features[minted] is { } feature)
        {
            minted.GetProperty("NewRequestToken")?.SetValue(feature, null);
            minted.GetProperty("NewRequestTokenString")?.SetValue(feature, null);
        }
    }

    /// <summary>
    /// The begin's admission, before anything of the request is bound: no one signed in for the session it acts for is 401, and
    /// a token that doesn't hold for that session 400, each the app's page, with nothing begun.
    /// </summary>
    public static async Task<IResult?> AdmitAsync(HttpContext http, IConsentSide side)
    {
        var back = Return(http);
        if (await side.SessionAsync(http) is not { } session)
        {
            return Refused(http, StatusCodes.Status401Unauthorized, SignIn, ConsentRefusal.SignInRequired, back);
        }
        // A token is good for the user it was rendered for: the session's, never the default scheme's (a bearer token's) caller.
        http.User = session;
        try
        {
            await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException e)
        {
            FormRefused(Logger(http), $"{http.Request.PathBase}{http.Request.Path}", e.Message, Trace(http));
            return Refused(http, StatusCodes.Status400BadRequest, Expired, ConsentRefusal.FormExpired, back);
        }
        return null;
    }

    /// <summary>
    /// The begin, admitted: <paramref name="begin"/> sent, the vendor's callback held to the one this mapping answers at
    /// (<paramref name="callback"/>, beneath the mount), and the browser sent on to the vendor with a cookie of the attempt's own.
    /// </summary>
    public static async Task<IResult> BegunAsync(HttpContext http, IOperation<OAuthConsentRequest>? begin, IConsentSide side, string? callback)
    {
        var back = Return(http);
        if (begin is null)
        {
            return Refused(http, StatusCodes.Status500InternalServerError, "The connection couldn't be begun.", ConsentRefusal.NotBegun, back);
        }
        var begun = await side.BeginAsync(http, begin);
        if (!begun.IsSuccess)
        {
            return Refused(http, ProblemView.StatusOf(begun.Error.Code, begun.Error.Kind), "The connection couldn't be begun.",
                Why(begun.Error, ConsentRefusal.NotBegun), back, refused: begun.Error);
        }
        var request = begun.Value;
        var here = $"{http.Request.PathBase.ToUriComponent()}{callback}";
        if (callback is null || !string.Equals(request.Callback.AbsolutePath, here, StringComparison.Ordinal))
        {
            // The vendor would send the browser where this mapping isn't: nothing set, so nothing finishes there either.
            CallbackElsewhere(Logger(http), $"{http.Request.PathBase}{http.Request.Path}", request.Callback.AbsolutePath, here, Trace(http));
            return Refused(http, StatusCodes.Status500InternalServerError, "The connection couldn't be begun.", ConsentRefusal.NotBegun, back);
        }
        var state = new Correlation(request.State, request.Scope, request.Callback.AbsolutePath, back) { Holder = request.Holder };
        http.Response.Cookies.Append(Name(http, request.State), Protector(http).Protect(JsonSerializer.Serialize(state), request.Until), Options(http, request.Callback.AbsolutePath, request.Until));
        return Results.Redirect(request.Authorize.AbsoluteUri);
    }

    /// <summary>The form's page as the browser addresses it, beneath the mount: its path escaped as one, its query but the step's marker.</summary>
    private static string Address(HttpRequest request)
    {
        var query = request.Query.ContainsKey(StepMarker)
            ? QueryString.Create(request.Query.Where(q => !string.Equals(q.Key, StepMarker, StringComparison.OrdinalIgnoreCase)))
            : request.QueryString;
        return $"{request.PathBase.ToUriComponent()}{request.Path.ToUriComponent()}{query.ToUriComponent()}";
    }

    /// <summary>Where the browser comes back to: the begin's <c>returnUrl</c>, else the form's own page, held beneath the mount.</summary>
    private static string Return(HttpContext http) => MountedAddress.Local(One(http.Request.Query["returnUrl"]) ?? Address(http.Request), http.Request);

    private static Task RenderFormAsync(HttpContext http, Type? page, ConsentFormState state)
    {
        if (page is not null)
        {
            return LeveePages.RenderAsync(http, page, state, StatusCodes.Status200OK, linksAlone: state.Connect is null);
        }
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        var body = state.Connect is { } connect
            ? $"""<form method="post" action="{WebUtility.HtmlEncode(connect.Action)}">{string.Concat(connect.Hidden.Select(h => $"""<input type="hidden" name="{WebUtility.HtmlEncode(h.Key)}" value="{WebUtility.HtmlEncode(h.Value)}" />"""))}<button type="submit">Connect</button></form>"""
            : $"""<p><a href="{WebUtility.HtmlEncode(state.Continue)}">Continue</a></p>""";
        return http.Response.WriteAsync($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><title>Connect</title></head><body><main>{body}</main></body></html>
            """, http.RequestAborted);
    }

    // __Secure- over https, as the attempt's; Strict, so only a navigation from the app's own page carries it back.
    private static string StepName(HttpRequest request) => request.IsHttps ? "__Secure-Levee.ConsentStep" : ".Levee.ConsentStep";

    private static ILogger Logger(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Consent");

    /// <summary>
    /// The callback: refused, before anything is sent and with the cookie kept, unless it carries one state and one code or error,
    /// on the path its attempt named, for the attempt this browser began; then the finish sent, and the browser sent back.
    /// </summary>
    public static async Task<IResult> CallbackAsync(HttpContext http, Func<OAuthConsentCallback, Task<Result<Unit>>> finish)
    {
        // A navigation back from the vendor's site, which never carries the Strict antiforgery cookie: whatever it answers, the
        // cookie the browser holds is kept, so a form open in another tab still posts.
        LeveePages.KeepAntiforgeryCookie(http);
        var query = http.Request.Query;
        var code = One(query["code"]);
        if (One(query["state"]) is not { } state || query["code"].Count + query["error"].Count != 1 || (code is null && One(query["error"]) is null)
            || Opened(http, state) is not { } correlation
            || !string.Equals(correlation.Callback, $"{http.Request.PathBase.ToUriComponent()}{http.Request.Path.ToUriComponent()}", StringComparison.Ordinal)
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
        var finished = await finish(new OAuthConsentCallback(correlation.Scope, state, code) { Holder = correlation.Holder });
        // Kept where the same link may finish yet (a key ring or a store that didn't answer, before or after the code was spent):
        // the store takes an attempt once, so a retry of one already spent is answered unknown, and forgets it then.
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
                ? "The connection may not have finished. Try the same link again in a moment; if it asks you to begin again, begin again."
                : "The connection didn't finish. Begin again.",
            Why(finished.Error, ConsentRefusal.NotFinished), MountedAddress.Local(correlation.Return, http.Request), retryable, finished.Error);
    }

    private static ConsentRefusal Why(Error error, ConsentRefusal otherwise) => error.Kind is ErrorKind.Unauthenticated ? ConsentRefusal.SignInRequired : otherwise;

    private static bool Retryable(Error error) => error.Code is LeveeErrors.ProviderCredentialUnavailable or LeveeErrors.StoreUnavailable;

    private static string? One(StringValues values) => values.Count == 1 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    /// <summary>
    /// What the cookie binds: the attempt's state, the scope its finish is sent in, the callback's path and where the browser goes
    /// after; and the holder a person's consent was begun for, none in a cookie set before it.
    /// </summary>
    private sealed record Correlation(string State, string Scope, string Callback, string Return)
    {
        public string? Holder { get; init; }
    }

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

    private static Refusal Refused(HttpContext http, int status, string message, ConsentRefusal refusal, string back, bool retryable = false,
        Error? refused = null) =>
        new Refusal(status, message, new ConsentRefusedState(refusal, back, retryable, Trace(http), Reason(http, refused)));

    // What the operation said is the log's in production; in Development, the person building the app reads it where they are.
    private static string? Reason(HttpContext http, Error? refused) =>
        refused is not null && http.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true ? $"{refused.Code}: {refused.Message}" : null;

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
            return Results.Text($"{message}{(state.Reason is { } reason ? $" {reason}" : "")} (trace {state.TraceId})", "text/plain", Encoding.UTF8, status)
                .ExecuteAsync(httpContext);
        }
    }

    private static string Trace(HttpContext http) => System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier;

    [LoggerMessage(LogLevel.Error, EventName = "ConsentCallbackElsewhere",
        Message = "A consent's begin at {Path} was answered with the callback {Callback}, and this mapping's callback is {Mapped}: the vendor would send the browser "
            + "where no check of this attempt answers, so nothing was set and the browser stays (trace {Trace}). "
            + "Fix: the provider's redirect URI and the callback MapLeveeConsent maps name one path, https://<your-app>{Mapped}.")]
    private static partial void CallbackElsewhere(ILogger logger, string path, string callback, string mapped, string trace);

    [LoggerMessage(LogLevel.Warning, EventName = "ConsentFormRefused",
        Message = "A consent's begin at {Path} was refused, nothing begun: its form's antiforgery token didn't hold ({Reason}) (trace {Trace}). "
            + "A token holds only for the user it was rendered for. Fix: render the begin's form on a page that requires the session the begin acts for "
            + "(in a Host, RequireAuthorization naming LeveeIdentitySession.Scheme), after that sign-in.")]
    private static partial void FormRefused(ILogger logger, string path, string reason, string trace);
}
