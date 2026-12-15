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

        Assert.Contains("AddLeveeIdentity's o.Paths.Token is /connect/token, which the app's own endpoint 'HTTP: GET /connect/token' answers too", token.Message,
            StringComparison.Ordinal);
        Assert.Contains("o => o.Paths.Token = \"/<your-path>\"", token.Message, StringComparison.Ordinal);
        Assert.Contains("AddLeveeIdentity's o.Paths.Pages.Login is /Identity/Account/Login", page.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_at_a_resources_metadata_is_refused_as_the_Host_starts()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db,
            map: app => app.MapGet("/.well-known/oauth-protected-resource/mcp", () => "the app's")));

        Assert.Contains("/.well-known/oauth-protected-resource/{**path} is where RFC 9728 puts the provider's document", refused.Message, StringComparison.Ordinal);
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
