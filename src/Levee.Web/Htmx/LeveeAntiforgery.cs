using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web;

/// <summary>
/// Every request that isn't a GET carries the page's antiforgery token: htmx sends it as a header (the runtime reads it from
/// <c>&lt;ViteAssets&gt;</c>'s meta), a plain form as Blazor's <c>&lt;AntiforgeryToken /&gt;</c> field.
/// </summary>
public static class LeveeAntiforgery
{
    internal const string Header = "RequestVerificationToken";

    /// <summary>
    /// After a sign-in (or out) mid-page, the token the page holds names the caller before it: this makes the signed-in
    /// caller's and hands it to the page (a <c>levee:antiforgery</c> event the runtime reads, into htmx's header and every form's
    /// field), so the next request isn't refused.
    /// </summary>
    public static HttpContext RotateAntiforgery(this HttpContext http, ClaimsPrincipal signedIn)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(signedIn);
        http.User = signedIn;
        var tokens = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        http.Response.Trigger(LeveeEvents.Antiforgery, new AntiforgeryDetail(tokens.RequestToken!, tokens.FormFieldName));
        return http;
    }

    /// <summary>
    /// Refuses a request that changes something without the page's token, whatever it binds: minimal API endpoints check one
    /// only when they bind a form. An endpoint that must take a post from elsewhere says so with <c>DisableAntiforgery()</c>.
    /// </summary>
    internal static async Task Validate(HttpContext http, RequestDelegate next)
    {
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method)
            || HttpMethods.IsTrace(http.Request.Method)
            || http.GetEndpoint()?.Metadata.GetMetadata<IAntiforgeryMetadata>() is { RequiresValidation: false }
            // A form endpoint's token was checked by UseAntiforgery already, and its form can't be read again until that's asked.
            || (http.Features.Get<IAntiforgeryValidationFeature>() is { } validated
                ? validated.IsValid
                : await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http)))
        {
            await next(http);
            return;
        }
        await LeveeResults.Failure(Error.Validation(LeveeErrors.AntiforgeryInvalid,
            "The page's antiforgery token is missing or no longer valid: reload the page and try again.")).ExecuteAsync(http);
    }
}
