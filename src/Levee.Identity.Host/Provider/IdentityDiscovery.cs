using OpenIddict.Server;

namespace Levee.Identity;

/// <summary>
/// Levee's own endpoints a web reaches server to server, named in discovery beside OpenIddict's, so a web finds them wherever
/// the Host put them (<see cref="LeveeIdentityPaths"/>) and under whatever it's mounted at.
/// </summary>
internal sealed class IdentityDiscovery(LeveeIdentityOptions options) : IOpenIddictServerHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>
{
    public const string GuestMerge = "levee_guest_merge_endpoint";
    public const string GuestEnd = "levee_guest_end_endpoint";
    public const string WebSession = "levee_web_session_endpoint";
    public const string Challenge = "levee_challenge_endpoint";
    public const string WebSessionWrite = "levee_web_session_write_endpoint";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleConfigurationRequestContext>()
        .UseSingletonHandler<IdentityDiscovery>()
        .SetOrder(OpenIddictServerHandlers.Discovery.AttachAdditionalMetadata.Descriptor.Order + 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleConfigurationRequestContext context)
    {
        // The issuer when the Host names one (never a host a request can forge), else the address the request reached it at.
        if ((options.Issuer ?? context.BaseUri) is not { } named)
        {
            return ValueTask.CompletedTask;
        }
        var root = IssuerUri.Directory(named);
        var paths = options.Paths;
        context.Metadata[GuestMerge] = new Uri(root, paths.GuestMerge[1..]).AbsoluteUri;
        context.Metadata[GuestEnd] = new Uri(root, paths.GuestEnd[1..]).AbsoluteUri;
        context.Metadata[Challenge] = new Uri(root, paths.Challenge[1..]).AbsoluteUri;
        context.Metadata[WebSession] = new Uri(root, paths.WebSession[1..]).AbsoluteUri;
        context.Metadata[WebSessionWrite] = new Uri(root, paths.WebSessionWrite[1..]).AbsoluteUri;
        return ValueTask.CompletedTask;
    }
}

internal static class IssuerUri
{
    /// <summary>
    /// <paramref name="issuer"/> as the directory its URLs are made beneath (<c>https://example.com/auth</c> is
    /// <c>https://example.com/auth/</c>), the issuer itself named exactly as the Host set it.
    /// </summary>
    public static Uri Directory(Uri issuer) =>
        issuer.AbsolutePath.EndsWith('/') ? issuer : new UriBuilder(issuer) { Path = issuer.AbsolutePath + "/" }.Uri;
}
