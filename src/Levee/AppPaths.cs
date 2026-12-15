namespace Levee;

/// <summary>
/// A path an app names for a route Levee maps: one of its own under whatever it's mounted at (the request's path base), so
/// it's written from the mount's root and is the route as written, never a template, a directory or another origin's.
/// </summary>
internal static class AppPaths
{
    /// <summary>Why <paramref name="path"/> isn't one, or null when it is. Whether it's distinct from the others is the caller's.</summary>
    public static string? Problem(string? path) => path switch
    {
        null or "" => "it's unset",
        _ when path[0] != '/' => "it isn't written from the root (/<your-path>)",
        "/" => "it's the root, every other route's",
        _ when path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal) => "a browser reads it as another origin",
        _ when path.IndexOfAny(['?', '#']) >= 0 => "it carries a query or a fragment",
        _ when path.Contains('%', StringComparison.Ordinal) => "it's escaped, which routing and a browser read apart",
        _ when path.Contains(':', StringComparison.Ordinal) => "a : makes it read as a scheme",
        _ when path.Contains(';', StringComparison.Ordinal) => "a ; ends it in a cookie's path",
        _ when path.EndsWith('/') => "it ends in /",
        _ when path.IndexOfAny(['{', '}', '*']) >= 0 => "it's a route template, not a path",
        _ when path[1..].Split('/').Any(s => s is "" or "." or "..") => "it has an empty, . or .. segment",
        _ when path.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) => "it has a space or a control character",
        _ => null,
    };

    /// <summary>Whether <paramref name="path"/> is <paramref name="under"/> or beneath it, segment by segment, as routing compares.</summary>
    public static bool Within(string path, string under) =>
        path.Equals(under, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(under + "/", StringComparison.OrdinalIgnoreCase);
}
