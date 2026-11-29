using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>What the response tells htmx: events to fire, where to swap, where to go.</summary>
public static class HtmxResponseExtensions
{
    private static readonly object TriggersKey = new();

    /// <summary>
    /// Fires <paramref name="name"/> on the element that sent the request once the response arrives; it bubbles to the
    /// document, where a layout element listens. Calls add up into one <c>HX-Trigger</c>; <paramref name="detail"/> is the
    /// event's <c>detail</c>.
    /// </summary>
    public static HttpResponse HxTrigger(this HttpResponse response, string name, object? detail = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var items = response.HttpContext.Items;
        if (items[TriggersKey] is not Dictionary<string, object?> triggers)
        {
            triggers = new Dictionary<string, object?>(StringComparer.Ordinal);
            items[TriggersKey] = triggers;
            response.OnStarting(() =>
            {
                response.Headers["HX-Trigger"] = JsonSerializer.Serialize(triggers, JsonSerializerOptions.Web);
                return Task.CompletedTask;
            });
        }
        triggers[name] = detail;
        return response;
    }

    /// <summary>A toast, shown by the layout's <c>&lt;levee-toasts&gt;</c>: a <c>levee:toast</c> event its template is filled from.</summary>
    public static HttpResponse HxToast(this HttpResponse response, string message, string kind = "info") =>
        response.HxTrigger(Events.Toast, new { message, kind });

    /// <summary>Swaps the response into <paramref name="selector"/> instead of the request's target (<c>HX-Retarget</c>).</summary>
    public static HttpResponse HxRetarget(this HttpResponse response, string selector) => Set(response, "HX-Retarget", selector);

    /// <summary>Swaps the response as <paramref name="swap"/> (<c>outerHTML</c>, <c>morph</c>) instead of the request's own (<c>HX-Reswap</c>).</summary>
    public static HttpResponse HxReswap(this HttpResponse response, string swap) => Set(response, "HX-Reswap", swap);

    /// <summary>Goes to <paramref name="url"/> the way a boosted link does, without a full reload (<c>HX-Location</c>).</summary>
    public static HttpResponse HxLocation(this HttpResponse response, string url) => Set(response, "HX-Location", url);

    /// <summary>Goes to <paramref name="url"/> with a full page load (<c>HX-Redirect</c>).</summary>
    public static HttpResponse HxRedirect(this HttpResponse response, string url) => Set(response, "HX-Redirect", url);

    /// <summary>Reloads the page the request came from (<c>HX-Refresh</c>).</summary>
    public static HttpResponse HxRefresh(this HttpResponse response) => Set(response, "HX-Refresh", "true");

    /// <summary>Puts <paramref name="url"/> in the address bar and the history (<c>HX-Push-Url</c>).</summary>
    public static HttpResponse HxPushUrl(this HttpResponse response, string url) => Set(response, "HX-Push-Url", url);

    /// <summary>Replaces the address bar's URL, adding no history (<c>HX-Replace-Url</c>).</summary>
    public static HttpResponse HxReplaceUrl(this HttpResponse response, string url) => Set(response, "HX-Replace-Url", url);

    private static HttpResponse Set(HttpResponse response, string header, string value)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        response.Headers[header] = value;
        return response;
    }
}

/// <summary>The events Levee's runtime listens for: one name on each side.</summary>
internal static class Events
{
    public const string Toast = "levee:toast";

    public const string Antiforgery = "levee:antiforgery";

    /// <summary>A live page's stream ended for good: the browser closes it rather than open it again.</summary>
    public const string Closed = "levee:closed";
}
