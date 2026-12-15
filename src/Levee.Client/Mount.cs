namespace Levee.Client;

/// <summary>
/// Where a request to the platform goes: beneath its address, path and all (<c>https://example.com/api</c> is the platform
/// mounted at <c>/api</c>), never at its origin's root, which a path written from <c>/</c> would reach.
/// </summary>
internal static class Mount
{
    public static Uri At(HttpClient http, string path)
    {
        var relative = path.TrimStart('/');
        if (http.BaseAddress is not { IsAbsoluteUri: true } address)
        {
            return new Uri(relative, UriKind.Relative);
        }
        var directory = address.AbsolutePath.EndsWith('/') ? address : new UriBuilder(address) { Path = address.AbsolutePath + "/", Query = "", Fragment = "" }.Uri;
        return new Uri(directory, relative);
    }
}
