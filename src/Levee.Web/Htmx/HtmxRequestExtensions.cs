using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>What htmx says about the request it sent, read from its headers.</summary>
public static class HtmxRequestExtensions
{
    /// <summary>htmx sent it (<c>HX-Request</c>).</summary>
    public static bool IsHtmx(this HttpRequest request) => Is(request, "HX-Request");

    /// <summary>An <c>hx-boost</c> navigation: htmx asked, but for a whole page.</summary>
    public static bool IsHtmxBoosted(this HttpRequest request) => Is(request, "HX-Boosted");

    /// <summary>Back or forward to a page htmx doesn't hold (its history cache is off): a whole page.</summary>
    public static bool IsHtmxHistoryRestore(this HttpRequest request) => Is(request, "HX-History-Restore-Request");

    /// <summary>An htmx request that swaps a fragment, not a boosted navigation or a history restore, which want the page.</summary>
    public static bool WantsFragment(this HttpRequest request) => request.IsHtmx() && !request.IsHtmxBoosted() && !request.IsHtmxHistoryRestore();

    /// <summary>The id of the element the response is swapped into (<c>HX-Target</c>), if it has one.</summary>
    public static string? HtmxTarget(this HttpRequest request) => Header(request, "HX-Target");

    /// <summary>The id of the element that sent the request (<c>HX-Trigger</c>), if it has one.</summary>
    public static string? HtmxTrigger(this HttpRequest request) => Header(request, "HX-Trigger");

    /// <summary>The name of the element that sent the request (<c>HX-Trigger-Name</c>), if it has one.</summary>
    public static string? HtmxTriggerName(this HttpRequest request) => Header(request, "HX-Trigger-Name");

    /// <summary>The URL the browser showed when htmx sent it (<c>HX-Current-URL</c>).</summary>
    public static string? HtmxCurrentUrl(this HttpRequest request) => Header(request, "HX-Current-URL");

    private static bool Is(HttpRequest request, string name)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.Equals(Header(request, name), "true", StringComparison.Ordinal);
    }

    private static string? Header(HttpRequest request, string name)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers[name] is [{ Length: > 0 } value] ? value : null;
    }
}
