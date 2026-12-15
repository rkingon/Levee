using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>What the response tells htmx: events to fire, where to swap, where to go.</summary>
public static class HtmxResponseExtensions
{
    private static readonly object TriggersKey = new();

    /// <summary>
    /// Fires <paramref name="event"/> on the element that sent the request once the response arrives, <paramref name="detail"/>
    /// its <c>detail</c> (camelCase, as the build's <c>events.d.ts</c> types it); it bubbles to the document, where a layout
    /// element listens. Calls add up into one <c>HX-Trigger</c>.
    /// </summary>
    public static HttpResponse Trigger<TDetail>(this HttpResponse response, HxEvent<TDetail> @event, TDetail detail)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(detail);
        return Add(response, @event.Name, detail);
    }

    /// <summary>As the other overload, for an event that carries no detail.</summary>
    public static HttpResponse Trigger(this HttpResponse response, HxEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return Add(response, @event.Name, null);
    }

    /// <summary>
    /// Has every <see cref="HxRegion"/> on the page showing <paramref name="region"/> fetch itself again once the response
    /// arrives (<c>Http.Response.RefreshRegion(NoteActivity.For(Tenant))</c>): what a write elsewhere on the page changed,
    /// whatever the answer swaps, a 204's included. A page showing no such region does nothing, and a pushed region, which
    /// its stream keeps, isn't refreshed. Calls add up, and add up with <see cref="Trigger(HttpResponse, HxEvent)"/>'s.
    /// </summary>
    public static HttpResponse RefreshRegion(this HttpResponse response, FragmentUrl region)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (region.Path is not { } url)
        {
            throw new ArgumentException("RefreshRegion is given a fragment URL never made: give it the one its region fetches, RefreshRegion(NoteActivity.For(Tenant)).", nameof(region));
        }
        if (region.Method != FragmentMethod.Get)
        {
            throw new ArgumentException($"RefreshRegion is given {url}, a fragment marked Method = FragmentMethod.{region.Method}, which no region fetches: "
                + "give it the Get fragment its region shows, the URL its <HxRegion Get> is given.", nameof(region));
        }
        // As the region wrote it, under the web's mount, which the browser compares it with.
        Triggers(response).Refreshed.Add(response.HttpContext.Request.PathBase + url);
        return response;
    }

    private static HttpResponse Add(HttpResponse response, string name, object? detail)
    {
        ArgumentNullException.ThrowIfNull(response);
        Triggers(response).Events[name] = detail;
        return response;
    }

    private static Raised Triggers(HttpResponse response)
    {
        var items = response.HttpContext.Items;
        if (items[TriggersKey] is not Raised raised)
        {
            raised = new Raised();
            items[TriggersKey] = raised;
            response.OnStarting(() =>
            {
                response.Headers["HX-Trigger"] = raised.Header();
                return Task.CompletedTask;
            });
        }
        return raised;
    }

    private sealed class Raised
    {
        /// <summary>Fired on body, outside what an event's name can be, so no app's event is taken for it.</summary>
        public const string RefreshRegions = "levee/refresh-regions";

        public Dictionary<string, object?> Events { get; } = new(StringComparer.Ordinal);

        public List<string> Refreshed { get; } = [];

        // Last: htmx fires each event after one naming a target on that target, and the app's are the requester's.
        public string Header() => JsonSerializer.Serialize(Refreshed.Count == 0 ? Events : new Dictionary<string, object?>(Events, StringComparer.Ordinal)
        {
            [RefreshRegions] = new { target = "body", urls = Refreshed.Distinct(StringComparer.Ordinal).ToArray() },
        }, JsonSerializerOptions.Web);
    }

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
