using System.Net;
using Levee.Identity;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Ending the provider's session: at once for a client that names who's signing out (the ID token it was given, even once
/// its session was revoked), for itself; asked first otherwise.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string WebSignedOut = "https://web.test/signout-callback-oidc";

    private const string OtherSignedOut = "https://other.test/signout-callback-oidc";

    private static async Task<HttpResponseMessage> EndSessionAsync(HttpClient http, string? hint, string back)
    {
        var query = $"connect/endsession?post_logout_redirect_uri={Uri.EscapeDataString(back)}"
            + (hint is null ? "" : $"&id_token_hint={Uri.EscapeDataString(hint)}");
        return await http.GetAsync(query, Ct);
    }

    private static bool AsksFirst(HttpResponseMessage answer) =>
        answer.StatusCode == HttpStatusCode.Redirect && new Uri(new Uri("https://localhost/"), answer.Headers.Location!).AbsolutePath == "/Identity/Account/Logout";

    [Fact]
    public async Task A_session_ended_by_its_own_web_after_revoking_it_signs_out_at_once_and_nothing_else_does()
    {
        var db = await DatabaseAsync();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "other", "other-secret", new Uri("https://other.test/signin-oidc"), new Uri(OtherSignedOut), Ct);
        }
        await using var app = await HostAsync(db);
        using var http = Client(app);
        using var someoneElse = Client(app);
        await UserAsync(app, "fay@example.test", "Correct-horse-7");
        await UserAsync(app, "gus@example.test", "Correct-horse-8");
        var tokens = await SignInAsync(http, "fay@example.test", "Correct-horse-7");
        var hint = tokens.GetProperty("id_token").GetString()!;
        var others = (await SignInAsync(someoneElse, "gus@example.test", "Correct-horse-8")).GetProperty("id_token").GetString()!;
        // The web revokes the session first, which revokes its ID token's entry with it.
        using (var revoked = await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["client_id"] = "web", ["client_secret"] = "web-secret", ["token"] = tokens.GetProperty("refresh_token").GetString()!,
                   ["token_type_hint"] = "refresh_token",
               }), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        }

        using var noHint = await EndSessionAsync(http, hint: null, WebSignedOut);
        using var anotherClient = await EndSessionAsync(http, hint, OtherSignedOut);
        using var anotherPerson = await EndSessionAsync(http, others, WebSignedOut);
        using var itself = await EndSessionAsync(http, hint, WebSignedOut);

        Assert.True(AsksFirst(noHint));
        Assert.True(AsksFirst(anotherClient));
        Assert.True(AsksFirst(anotherPerson));
        Assert.Equal(HttpStatusCode.Redirect, itself.StatusCode);
        Assert.StartsWith(WebSignedOut, itself.Headers.Location!.ToString(), StringComparison.Ordinal);
    }
}
