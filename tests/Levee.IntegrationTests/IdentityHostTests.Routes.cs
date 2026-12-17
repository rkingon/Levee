using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary>An endpoint of the app's that answers what the provider answers is refused as the Host starts; one beside it starts.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task An_apps_own_endpoint_at_a_providers_endpoint_or_page_is_refused_as_the_Host_starts_with_where_to_move_it()
    {
        var db = await DatabaseAsync();

        var token = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, map: app => app.MapGet("/connect/token", () => "the app's")));
        var page = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, map: app => app.MapGet("/Identity/Account/Login", () => "the app's")));

        Assert.Contains("Sign-in's o.Paths.Token answers /connect/token, and the app's own endpoint 'HTTP: GET /connect/token' is mapped there too", token.Message,
            StringComparison.Ordinal);
        Assert.Contains("host.Identity(o => o.Paths.Token = \"/<your-path>\"))", token.Message, StringComparison.Ordinal);
        Assert.Contains("Sign-in's o.Paths.Pages.Login answers /Identity/Account/Login", page.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_of_the_providers_paths_that_meet_are_refused_with_the_fix_on_the_one_the_app_moved()
    {
        var db = await DatabaseAsync();

        var provider = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => o.Paths.Token = "/connect/authorize"));
        var host = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => o.Paths.Keys = "/health/live"));

        Assert.Contains("host.Identity(o => o.Paths.Token = \"/<your-path>\"))", provider.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("o => o.Paths.Authorize = ", provider.Message, StringComparison.Ordinal);
        Assert.Contains("builder.AddLeveeHost(host => host.Identity(o => o.Paths.Keys = \"/<your-path>\"))", host.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("o => o.Paths.Live = ", host.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_at_a_resources_metadata_is_refused_as_the_Host_starts()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db,
            map: app => app.MapGet("/.well-known/oauth-protected-resource/mcp", () => "the app's")));

        Assert.Contains("/.well-known/oauth-protected-resource/mcp is where RFC 9728 puts the provider's document, and the app's own endpoint 'HTTP: GET /.well-known/oauth-protected-resource/mcp' is mapped there too", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A mounted issuer's resource has two forms of its document's path: its route's, and its URL's whole path, the mount and all.</summary>
    [Theory]
    [InlineData("/.well-known/oauth-protected-resource/mcp")]
    [InlineData("/.well-known/oauth-protected-resource/auth/mcp")]
    public async Task An_apps_own_endpoint_at_a_mounted_issuers_resource_metadata_is_refused_as_the_Host_starts(string path)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, issuer: "https://localhost/auth/",
            map: app => app.MapGet(path, () => "the app's")));

        Assert.Contains($"{path} is where RFC 9728 puts the provider's document, and the app's own endpoint 'HTTP: GET {path}' is mapped there too", refused.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_no_request_of_the_providers_reaches_starts_beside_it()
    {
        var db = await DatabaseAsync();

        await using var app = await HostAsync(db, map: app =>
        {
            app.MapGet("/connect/token/{id}", (string id) => id).AllowAnonymous();
            app.MapPost("/connect/guest/merge/{id}", (string id) => id);
        });
        using var client = app.GetTestClient();

        Assert.Equal("7", await client.GetStringAsync(new Uri("/connect/token/7", UriKind.Relative), Ct));
    }
}
