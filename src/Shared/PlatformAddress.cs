namespace Levee;

/// <summary>
/// Where another Levee platform serves its operations, by the one rule <c>dotnet levee connect</c> and the provider client
/// both read an address with, so what was connected to is what's called.
/// </summary>
internal static class PlatformAddress
{
    /// <summary>
    /// <paramref name="address"/> ending in <c>/</c>, so an operation's name goes under it whole; one naming no path means the
    /// default (<c>LeveePaths.Operations</c>), <c>/ops</c>.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(address))]
    public static Uri? Operations(Uri? address) =>
        address is not { IsAbsoluteUri: true } ? address
        : new Uri(address.GetLeftPart(UriPartial.Authority) + (address.AbsolutePath.Trim('/') is { Length: > 0 } path ? $"/{path}/" : "/ops/"));
}
