using Microsoft.AspNetCore.Http;

namespace Levee;

// Compiled into Levee.Web and Levee.AspNetCore from this one file: a web's sign-in and a consent, in a web or a Host part,
// hold a return address to the same mount.

/// <summary>A return address held to where the app is mounted (its request's path base), as the browser reads it.</summary>
internal static class MountedAddress
{
    /// <summary>
    /// Whether a path (a return address, a <c>Referer</c>'s, htmx's <c>HX-Current-URL</c>'s) is under the request's path base, on a
    /// segment's boundary: one of the host's other apps (<c>/other</c>, <c>/application</c> beside <c>/app</c>) is never this one's.
    /// Read decoded, and never with a dot segment or a backslash, which the browser resolves away or reads as a slash
    /// (<c>/app/../other</c> and <c>/app/..\other</c> are <c>/other</c>).
    /// </summary>
    public static bool Within(string path, HttpRequest request)
    {
        var decoded = PathString.FromUriComponent(path);
        return decoded.Value?.Contains('\\', StringComparison.Ordinal) != true && decoded.Value?.Split('/').Any(s => s is "." or "..") != true
            && (!request.PathBase.HasValue || decoded.StartsWithSegments(request.PathBase, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><paramref name="returnUrl"/> where it's local and under the request's path base, else the mount's root.</summary>
    public static string Local(string? returnUrl, HttpRequest request) =>
        returnUrl is { Length: > 0 } url && ReturnAddress.IsLocal(url) && Within(url.Split('?', '#')[0], request) ? url : $"{request.PathBase}/";
}
