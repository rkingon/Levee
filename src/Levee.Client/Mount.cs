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
        var directory = Directory(address);
        var at = new Uri(directory, relative);
        // Never another origin, nor above the mount, which the caller's credentials go with.
        return Beneath(at, directory) ? at
            : throw new InvalidOperationException($"'{path}' leads away from the platform's address, {directory}: name a path beneath it.");
    }

    /// <summary><paramref name="address"/> as the directory its requests are made beneath.</summary>
    public static Uri Directory(Uri address) =>
        address.AbsolutePath.EndsWith('/') && address.Query.Length == 0 && address.Fragment.Length == 0 ? address
            : new UriBuilder(address) { Path = address.AbsolutePath.EndsWith('/') ? address.AbsolutePath : address.AbsolutePath + "/", Query = "", Fragment = "" }.Uri;

    /// <summary>Whether <paramref name="at"/> is <paramref name="directory"/>, or beneath it, on its origin.</summary>
    public static bool Beneath(Uri at, Uri directory) =>
        at.IsAbsoluteUri && string.Equals(at.GetLeftPart(UriPartial.Authority), directory.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
        && at.AbsolutePath.StartsWith(directory.AbsolutePath, StringComparison.Ordinal);
}
