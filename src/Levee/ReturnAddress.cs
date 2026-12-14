namespace Levee;

/// <summary>
/// A return address as the browser reads it: kept only where it's root-relative and stays on this origin, judged as ASP.NET's
/// <c>IsLocalUrl</c> would and stricter, since a browser drops a tab or a newline (<c>/</c>, a tab, <c>/</c> is another host) and
/// <c>~/</c> is the app's root to ASP.NET alone. Anything else is home.
/// </summary>
internal static class ReturnAddress
{
    public static bool IsLocal(string url) =>
        url.Length > 0 && url[0] == '/' && (url.Length == 1 || url[1] is not ('/' or '\\')) && !url.Any(char.IsControl);

    public static string Local(string? returnUrl) => returnUrl is { Length: > 0 } url && IsLocal(url) ? url : "/";
}
