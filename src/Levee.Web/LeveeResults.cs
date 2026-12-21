using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Levee.Web;

/// <summary>
/// What a web's endpoint answers: a component as a fragment for htmx to swap, the form again when its input was refused,
/// or an operation's failure as the browser should see it.
/// </summary>
[Brief("A form whose input may be refused",
    Shape = "<HxForm Post=\"@SaveNote.For(Tenant)\"> to a post fragment; refused (ErrorKind.Validation, or return Refuse(\"text\", \"...\")), the form again under @if (Refused is not null), 422, errors beside fields (Refused.For(\"text\")). An app's endpoint: LeveeResults.Invalid<TForm>(...).",
    Index = "`<HxForm Post=\"@SaveNote.For(tenant)\">` to a post fragment answering the form again, 422",
    Doc = "docs/web.md#Failures and 422")]
public static partial class LeveeResults
{
    /// <summary>
    /// <typeparamref name="TComponent"/> rendered alone (no layout), whole before it's sent: what htmx swaps. <paramref name="parameters"/>
    /// is an anonymous object or a dictionary of its parameters.
    /// </summary>
    public static IResult Fragment<TComponent>(object? parameters = null) where TComponent : IComponent =>
        new RazorComponentResult<TComponent>(Parameters.From(parameters)) { PreventStreamingRendering = true };

    /// <summary>
    /// The form again, its input refused (its errors among <paramref name="parameters"/>), answered 422: htmx swaps it into the
    /// form's own target, as it would a success, so the form shows what's wrong where it is.
    /// </summary>
    public static IResult Invalid<TForm>(object? parameters = null) where TForm : IComponent =>
        new RazorComponentResult<TForm>(Parameters.From(parameters)) { StatusCode = StatusCodes.Status422UnprocessableEntity, PreventStreamingRendering = true };

    /// <summary>
    /// An operation's failure, at its kind's status. To htmx it's the problem, which the layout's <c>&lt;levee-failure&gt;</c>
    /// shows (signed out, the browser goes to the web's sign-in and back to its page); to a whole page it's the status alone,
    /// so the app's status pages (<c>UseStatusCodePagesWithReExecute</c>) render it.
    /// </summary>
    public static IResult Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new FailureResult(error, null);
    }

    /// <summary>A session that ended, answered to htmx as a failure that sends the browser to <paramref name="signIn"/>, the whole page.</summary>
    internal static IResult SignInAgain(Error error, string signIn) => new FailureResult(error, signIn);

    /// <summary>
    /// <paramref name="result"/> answered: its value through <paramref name="ok"/>; a validation failure through
    /// <paramref name="invalid"/> (the form again, with <see cref="Error.Fields"/>) when there is one; any other failure as
    /// <see cref="Failure(Error)"/>.
    /// </summary>
    public static IResult Answer<T>(Result<T> result, Func<T, IResult> ok, Func<Error, IResult>? invalid = null)
    {
        ArgumentNullException.ThrowIfNull(ok);
        if (result.IsSuccess)
        {
            return ok(result.Value);
        }
        return result.Error is { Kind: ErrorKind.Validation } refused && invalid is not null ? invalid(refused) : Failure(result.Error!);
    }

    private sealed partial class FailureResult(Error error, string? signIn) : IResult
    {
        /// <summary>The page just reloaded for a refusal of no one: a refusal while it's held isn't reloaded again.</summary>
        private const string Reloaded = "Reloaded";

        /// <summary>Long enough to span a reload and the fragments it loads, short enough that a later refusal reloads again.</summary>
        private static readonly TimeSpan ReloadedFor = TimeSpan.FromSeconds(10);

        [LoggerMessage(LogLevel.Error, "The platform refused this web's caller ({Code}) again as the page loaded once more to refresh its sign-in, "
            + "so it isn't loaded again: the platform doesn't accept what the web forwards, and no reload changes that. Fix: the web's "
            + "LeveeClient calls the Host it signs in for (Levee:Platform), and that Host's bearer validation trusts the issuer the web signs "
            + "in with (Identity:Authority) and the audience its tokens carry; Levee:Platform and the issuer may each be any origin.")]
        private static partial void LogRefusedAgain(ILogger logger, string code);

        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            if (ReferenceEquals(httpContext.Items[LeveeSignIn.SendAgainItem], error))
            {
                SendAgain(httpContext);
                return;
            }
            var problem = ProblemView.From(error, System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? httpContext.TraceIdentifier);
            response.StatusCode = problem.Status;
            if (error.RetryAfter is { } after)
            {
                response.Headers.RetryAfter = ((int)Math.Ceiling(after.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            if (!httpContext.Request.IsHtmx())
            {
                return;
            }
            // Already on the app's own sign-in page, a fragment of it refused as no one: sent there again, or reloaded, the page
            // would lose where it goes back to, and be refused again as it loads. Someone signed in reloads as ever.
            if (!(error.Kind == ErrorKind.Unauthenticated && !httpContext.User.SignedIn() && SessionGuard.OnSignInAgain(httpContext.Request)))
            {
                Navigate(httpContext);
            }
            response.ContentType = "application/problem+json";
            await JsonSerializer.SerializeAsync(response.Body, problem, LeveeJson.Options, httpContext.RequestAborted);
        }

        /// <summary>The browser sent on as the failure asks: to sign in, or the page loaded again.</summary>
        private void Navigate(HttpContext http)
        {
            var response = http.Response;
            if (signIn is not null)
            {
                response.HxRedirect(signIn);
            }
            // Signed out, to the web's sign-in and back to the page: a reload would show a page that doesn't ask for one the same
            // form again, empty. Signed in, the session's own sign-in (its refresh, its guard) takes over as the page reloads.
            else if (error.Kind == ErrorKind.Unauthenticated && !http.User.SignedIn() && SignInTo(http) is { } to)
            {
                response.HxRedirect($"{to}?returnUrl={Uri.EscapeDataString(SessionGuard.Page(http.Request))}");
            }
            // Signed in, the reload is bounded: refused again as it loads, the platform refuses what the web forwards.
            else if (error.Kind == ErrorKind.Unauthenticated && http.User.SignedIn())
            {
                Reload(http);
            }
            else if (error.Kind == ErrorKind.Unauthenticated)
            {
                response.HxRefresh();
            }
        }

        /// <summary>
        /// A guest start that just reserved its guest's credential, sent again by the browser itself: a 307, which keeps the post's
        /// method and body (its antiforgery token, its key), to the address the browser sent it to, marked so it's sent round
        /// once at most, and nothing else. The address is the query alone, which the browser resolves against the one it posted
        /// to, under whatever mount it's at.
        /// </summary>
        private static void SendAgain(HttpContext http)
        {
            var query = LeveeSignIn.SentQuery(http);
            http.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
            http.Response.Headers.Location = $"?{(query.Length > 0 ? query + "&" : "")}{LeveeSignIn.SentAgain}=1";
            http.Response.Headers.CacheControl = "no-store";
        }

        /// <summary>
        /// The page loaded again, for its session's own sign-in to take over, once: refused again as it loads, the platform
        /// refuses what the web forwards whoever is signed in, and every load would be refused, so it's shown and logged.
        /// </summary>
        private void Reload(HttpContext http)
        {
            var environment = http.RequestServices.GetService<IHostEnvironment>();
            var marker = environment is null ? LeveeCookies.Name(Reloaded, "web") : LeveeCookies.Name(Reloaded, environment);
            if (http.Request.Cookies.ContainsKey(marker))
            {
                if (http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(LeveeResults)) is { } log)
                {
                    LogRefusedAgain(log, error.Code);
                }
                return;
            }
            http.Response.HxRefresh();
            http.Response.Cookies.Append(marker, "1", new CookieOptions
            {
                HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, IsEssential = true, MaxAge = ReloadedFor,
                Path = http.Request.PathBase.HasValue ? http.Request.PathBase.Value : "/",
            });
        }

        /// <summary>
        /// Where a browser that's no one signs in: the app's own page where it names one, else the web's sign-in where it's mapped;
        /// null for a web that maps neither.
        /// </summary>
        private static string? SignInTo(HttpContext http)
        {
            var (again, signIn) = (LeveeSignIn.SignInAgainOf(http.RequestServices), LeveeSignIn.SignInPathOf(http.RequestServices));
            return again is not null && (signIn is null || SignInMapped(http)) ? LeveeSignIn.SignInAgainAt(http.Request, again)
                : SignInMapped(http) ? $"{http.Request.PathBase}{signIn}"
                : null;
        }

        // Development's sign-in and Levee.Identity's both answer where the web signs in, taking returnUrl; a public web maps neither.
        private static bool SignInMapped(HttpContext http) =>
            http.RequestServices.GetService<EndpointDataSource>()?.Endpoints.Any(e => e is RouteEndpoint route
                && string.Equals(route.RoutePattern.RawText, LeveeSignIn.SignInPathOf(http.RequestServices), StringComparison.OrdinalIgnoreCase)
                && route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) == true) == true;
    }
}

internal static class Parameters
{
    public static IReadOnlyDictionary<string, object?> From(object? parameters) => parameters switch
    {
        null => new Dictionary<string, object?>(StringComparer.Ordinal),
        IReadOnlyDictionary<string, object?> given => given,
        _ => parameters.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(parameters), StringComparer.Ordinal),
    };
}
