using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web;

/// <summary>
/// What a web's endpoint answers: a component as a fragment for htmx to swap, the form again when its input was refused,
/// or an operation's failure as the browser should see it.
/// </summary>
[Brief("A form whose input may be refused",
    Shape = "<HxForm Post=\"@SaveNote.For(Tenant)\"> to a post fragment; refused (ErrorKind.Validation, or return Refuse(\"text\", \"...\")), the form again under @if (Refused is not null), 422, errors beside fields (Refused.For(\"text\")). An app's endpoint: LeveeResults.Invalid<TForm>(...).",
    Index = "`<HxForm Post=\"@SaveNote.For(tenant)\">` to a post fragment answering the form again, 422",
    Doc = "docs/web.md#Failures and 422")]
public static class LeveeResults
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

    private sealed class FailureResult(Error error, string? signIn) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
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
            if (signIn is not null)
            {
                response.HxRedirect(signIn);
            }
            // Signed out, to the web's sign-in and back to the page: a reload would show a page that doesn't ask for one the same
            // form again, empty. Signed in, the session's own sign-in (its refresh, its guard) takes over as the page reloads.
            else if (error.Kind == ErrorKind.Unauthenticated && !httpContext.User.SignedIn() && SignInMapped(httpContext))
            {
                response.HxRedirect($"{httpContext.Request.PathBase}{LeveeSignIn.SignInPathOf(httpContext.RequestServices)}?returnUrl={Uri.EscapeDataString(SessionGuard.Page(httpContext.Request))}");
            }
            else if (error.Kind == ErrorKind.Unauthenticated)
            {
                response.HxRefresh();
            }
            response.ContentType = "application/problem+json";
            await JsonSerializer.SerializeAsync(response.Body, problem, LeveeJson.Options, httpContext.RequestAborted);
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
