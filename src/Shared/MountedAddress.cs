using Microsoft.AspNetCore.Http;

namespace Levee;

// Compiled into Levee.Web and Levee.AspNetCore from this one file: a web's sign-in and a consent, in a web or a Host part,
// hold a return address to the same mount.

/// <summary>A return address held to where the app is mounted (its request's path base), as the browser reads it.</summary>
internal static class MountedAddress
{
    /// <summary><paramref name="returnUrl"/> where it's a path of this app's, under its path base (<see cref="Beneath"/>), else the mount's root.</summary>
    public static string Local(string? returnUrl, HttpRequest request) => Beneath(returnUrl, request) ?? $"{request.PathBase}/";

    /// <summary>
    /// <paramref name="url"/> (a return address, a <c>Referer</c>'s or htmx's <c>HX-Current-URL</c>'s path and query) where it's a
    /// path of this app's, else null: under its path base on a segment's boundary, so one of the host's other apps
    /// (<c>/other</c>, <c>/application</c> beside <c>/app</c>) is never this one's. A browser resolves a dot segment and reads \ as
    /// / before it asks (<c>/app/../other</c> is <c>/other</c>), so neither is one. The mount is compared as the proxy forwarded
    /// it, exactly, since the proxy's own match may be case-sensitive (<c>/App</c> may be another app), and the path goes on
    /// written from what it decodes to, so a spelling the browser keeps (<c>/%61pp</c>) and a proxy matches literally can't
    /// leave it; one that still decodes further (<c>%252e</c>) is refused.
    /// </summary>
    public static string? Beneath(string? url, HttpRequest request)
    {
        if (url is not { Length: > 0 } || !ReturnAddress.IsLocal(url))
        {
            return null;
        }
        var end = url.IndexOfAny(['?', '#']);
        var path = PathString.FromUriComponent(end < 0 ? url : url[..end]);
        if (path.Value!.Contains('\\', StringComparison.Ordinal) || path.Value.Split('/').Any(s => s is "." or ".."))
        {
            return null;
        }
        if (!request.PathBase.HasValue)
        {
            return url;
        }
        return path.StartsWithSegments(request.PathBase, StringComparison.Ordinal) && !path.Value.Contains('%', StringComparison.Ordinal)
            ? path.ToUriComponent() + (end < 0 ? "" : url[end..])
            : null;
    }
}
