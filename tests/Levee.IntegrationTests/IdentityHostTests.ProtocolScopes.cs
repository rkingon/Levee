using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Levee.IntegrationTests;

/// <summary>
/// A connector that asks OpenID Connect's scopes (<c>openid</c>, <c>profile</c>) beside the resource's words or instead of
/// them, as ChatGPT's does: they're never access words, an ID token names the member by <c>sub</c> alone, and a client kept
/// before they were taken asks for them as it is.
/// </summary>
public sealed partial class IdentityHostTests
{
    // What an ID token carries of OpenID Connect's and OpenIddict's own (its session, when its member signed in), beside the one
    // claim about the member, sub.
    private static readonly string[] Protocol = ["iss", "aud", "exp", "iat", "nbf", "azp", "at_hash", "c_hash", "jti", "oi_au_id", "oi_tkn_id", "nonce", "sid", "auth_time"];

    private static JsonElement Payload(string jwt) =>
        JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(Padded(jwt.Split('.')[1])));

    // The scope granted: the token response's, or, left out as RFC 6749 §5.1 has it, the one asked for.
    private static string[] Scopes(JsonElement tokens, string? asked = null) =>
        [.. (tokens.TryGetProperty("scope", out var scope) ? scope.GetString()! : asked!).Split(' ').Order(StringComparer.Ordinal)];

    [Fact]
    public async Task A_connector_asking_openid_and_profile_alone_is_asked_for_the_resources_words_and_its_id_token_names_the_member_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");

        var flow = Start(scope: "openid profile offline_access");
        var asked = await SignedInAsync(http, flow.Authorize, "ada@example.test", "Correct-horse-1");
        var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
        var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, asked))["code"]!);

        // The resource's every word on the page, as for a client asking none; the protocol's scopes aren't words it shows.
        Assert.Contains("<code>integration</code>", page, StringComparison.Ordinal);
        Assert.Contains("<code>keys</code>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<code>openid</code>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<code>profile</code>", page, StringComparison.Ordinal);
        Assert.Equal(["integration", "keys", "offline_access", "openid", "profile"], Scopes(tokens));
        var id = Payload(tokens.GetProperty("id_token").GetString()!);
        Assert.Equal(ada, id.GetProperty("sub").GetString());
        Assert.True(id.GetProperty("auth_time").GetInt64() > 0);
        Assert.DoesNotContain(id.EnumerateObject().Select(p => p.Name), n => n != "sub" && !Protocol.Contains(n));
        var called = await McpAsync(http, "tools/call", Call("identity_keys_list", new { scope = "acme" }), tokens.GetProperty("access_token").GetString());
        Assert.False(called.Body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean(), called.Body.ToString());

        // Refreshed as it was granted; narrowed to what a refresh names, an ID token only where it names openid; naming no word, refused.
        var renewed = await RenewAsync(http, tokens);
        var renewedId = Payload(renewed.GetProperty("id_token").GetString()!);
        Assert.Equal((ada, id.GetProperty("auth_time").GetInt64()), (renewedId.GetProperty("sub").GetString(), renewedId.GetProperty("auth_time").GetInt64()));
        var narrowed = await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", renewed.GetProperty("refresh_token").GetString()!),
            ("client_id", ClientId), ("resource", Mcp), ("scope", "openid integration"));
        Assert.Equal(["integration", "openid"], Scopes(narrowed, asked: "openid integration"));
        Assert.True(narrowed.TryGetProperty("id_token", out _));
        var keys = await McpAsync(http, "tools/call", Call("identity_keys_list", new { scope = "acme" }), narrowed.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, keys.Status);
        var protocolAlone = await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", narrowed.GetProperty("refresh_token").GetString()!),
            ("client_id", ClientId), ("resource", Mcp), ("scope", "openid"));
        Assert.Equal("invalid_scope", protocolAlone.GetProperty("error").GetString());
        var wordsAlone = await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", narrowed.GetProperty("refresh_token").GetString()!),
            ("client_id", ClientId), ("resource", Mcp), ("scope", "integration"));
        Assert.False(wordsAlone.TryGetProperty("id_token", out _), wordsAlone.ToString());
        var read = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), wordsAlone.GetProperty("access_token").GetString());
        Assert.False(read.Body.GetProperty("result").TryGetProperty("isError", out var failed) && failed.GetBoolean(), read.Body.ToString());

        // Its ID token names a member and none of their sign-ins: presented to sign out, it signs the browser out only once asked.
        using var signOut = await http.GetAsync("connect/endsession?id_token_hint=" + Uri.EscapeDataString(tokens.GetProperty("id_token").GetString()!), Ct);
        Assert.True(AsksFirst(signOut), signOut.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_connector_asking_its_words_alone_gets_no_id_token()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var bo = await UserAsync(app, "bo@example.test", "Correct-horse-2");
        await MemberAsync(db, "acme", bo, "owner");

        var tokens = await ConnectAsync(http, "bo@example.test", "Correct-horse-2", scope: "integration");

        Assert.False(tokens.TryGetProperty("id_token", out _), tokens.ToString());
        Assert.Equal(["integration", "offline_access"], Scopes(tokens));
    }

    [Fact]
    public async Task A_client_kept_before_protocol_scopes_were_taken_asks_for_them_as_it_is_and_the_tools_own_clients_dont()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, registration: true);
        using var http = Connector(app);
        var cy = await UserAsync(app, "cy@example.test", "Correct-horse-3");
        await MemberAsync(db, "acme", cy, "owner");
        using var registered = await http.PostAsync("connect/register",
            JsonContent.Create(new { client_name = "Registered", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none" }), Ct);
        var clientId = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString()!;

        // Its row as it was kept, with no scope:profile, which the Tool's own client hasn't either.
        using (var scope = app.Services.CreateScope())
        {
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var client = (await applications.FindByClientIdAsync(clientId, Ct))!;
            var tools = (await applications.FindByClientIdAsync("acme-live", Ct))!;
            const string Profile = OpenIddictConstants.Permissions.Prefixes.Scope + OpenIddictConstants.Scopes.Profile;
            Assert.DoesNotContain(Profile, await applications.GetPermissionsAsync(client, Ct));
            Assert.True(await applications.HasPermissionAsync(client, Profile, Ct));
            Assert.False(await applications.HasPermissionAsync(tools, Profile, Ct));
        }
        var flow = Start(clientId, scope: "openid profile integration");
        var returned = Returned(await AnswerAsync(http, await SignedInAsync(http, flow.Authorize, "cy@example.test", "Correct-horse-3")));
        var tokens = await ExchangeAsync(http, flow, returned["code"]!, clientId);

        Assert.Equal(["integration", "offline_access", "openid", "profile"], Scopes(tokens));
        Assert.Equal(cy, Payload(tokens.GetProperty("id_token").GetString()!).GetProperty("sub").GetString());
    }
}
