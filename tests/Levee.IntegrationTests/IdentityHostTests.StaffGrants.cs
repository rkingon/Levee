using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// Staff granted by the platform: matched as they sign in by an address they verified, admitted as staff where the app's
/// decision says, and held to the grant as each token is used, so a grant revoked ends what it issued from its next call.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly SystemPrincipal PlatformAdmin = new("platform-admin");

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerOptions.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>A grant sent as the platform's own server sends the first: its client's token, the operation's body as it is.</summary>
    private static async Task<StaffSeen> StaffGrantAsync(WebApplication app, string operation, object body)
    {
        using var http = Client(app);
        var platform = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .GetProperty("access_token").GetString();
        var granted = await SendAsync(http, operation, body, platform);
        Assert.True(granted.Status == HttpStatusCode.OK, granted.Body.ToString());
        return granted.Body.Deserialize<StaffSeen>(Wire)!;
    }

    private static Task<StaffSeen> StaffGrantAsync(WebApplication app, string address) => StaffGrantAsync(app, "staff.grant", new { address });

    private static async Task StaffRevokedAsync(WebApplication app, Guid grant) =>
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct)).Value);

    [Fact]
    public async Task Staff_granted_by_address_sign_in_as_staff_and_a_revoked_grant_refuses_their_token_from_its_next_call()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), staff: true);
        var kim = await UserAsync(app, "kim.staff@example.test", "Correct-horse-51");
        await ConfirmedAsync(app, kim, "kim.staff@example.test");
        var grant = await StaffGrantAsync(app, "Kim.Staff@example.test");
        using var http = Client(app);
        await PasswordAsync(http, "kim.staff@example.test", "Correct-horse-51");

        var admin = await AuthorizedAsync(http, "admin");
        var before = await WhoAsync(http, admin);
        var matched = LastAsked(kim, "admin").Granted;
        await StaffRevokedAsync(app, grant.Id);
        var after = await SendAsync(http, "identity.whoami", new { }, admin.GetProperty("access_token").GetString());
        var refreshed = await RefreshedAsync(http, admin, "admin");
        var again = await AuthorizedAsync(http, "admin");

        Assert.Equal(("StaffMember", kim), (before.Kind, before.Subject));
        Assert.True(matched);
        Assert.Equal(HttpStatusCode.Unauthorized, after.Status);
        Assert.Equal("invalid_grant", Error(refreshed));
        Assert.Equal(("access_denied", "This account doesn't sign in here."), (Error(again), again.GetProperty("error_description").GetString()));
        Assert.False(again.TryGetProperty("error_uri", out _));
    }

    [Fact]
    public async Task A_code_issued_under_a_grant_revoked_before_its_exchanged_is_refused_whatever_grant_matches_now()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), staff: true);
        var lee = await UserAsync(app, "lee.staff@example.test", "Correct-horse-52");
        await ConfirmedAsync(app, lee, "lee.staff@example.test");
        var grant = await StaffGrantAsync(app, "lee.staff@example.test");
        using var http = Client(app);
        await PasswordAsync(http, "lee.staff@example.test", "Correct-horse-52");
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var authorized = await http.GetAsync($"connect/authorize?client_id=admin&response_type=code&scope=openid%20offline_access"
            + $"&redirect_uri={Uri.EscapeDataString(Web)}&code_challenge={challenge}&code_challenge_method=S256&state=s", Ct);
        var code = System.Web.HttpUtility.ParseQueryString(authorized.Headers.Location!.Query)["code"]!;

        await StaffRevokedAsync(app, grant.Id);
        await StaffGrantAsync(app, "lee.staff@example.test");
        var exchanged = await TokenAsync(http, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Web), ("client_id", "admin"),
            ("client_secret", "admin-secret"), ("code_verifier", verifier));
        var signedInAgain = await AuthorizedAsync(http, "admin");

        Assert.Equal("invalid_grant", Error(exchanged));
        Assert.Equal("StaffMember", (await WhoAsync(http, signedInAgain)).Kind);
    }

    [Fact]
    public async Task A_staff_session_refreshed_once_an_older_grant_matches_too_is_still_held_to_the_grant_it_was_admitted_by()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), staff: true);
        var noa = await UserAsync(app, "noa.staff@example.test", "Correct-horse-54");
        await ConfirmedAsync(app, noa, "noa.staff@example.test");
        var older = await StaffGrantAsync(app, "noa.staff@corp.example.test");
        var admitted = await StaffGrantAsync(app, "noa.staff@example.test");
        using var http = Client(app);
        await PasswordAsync(http, "noa.staff@example.test", "Correct-horse-54");
        var admin = await AuthorizedAsync(http, "admin");

        await ConfirmedAsync(app, noa, "noa.staff@corp.example.test");
        var refreshed = await RefreshedAsync(http, admin, "admin");
        var listed = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ListStaff(), PlatformAdmin, Ct)).Value;
        await StaffRevokedAsync(app, admitted.Id);
        var after = await SendAsync(http, "identity.whoami", new { }, refreshed.GetProperty("access_token").GetString());
        var again = await RefreshedAsync(http, refreshed, "admin");

        Assert.Equal([noa], listed.Single(g => g.Id == older.Id).Subjects);
        Assert.Equal(HttpStatusCode.Unauthorized, after.Status);
        Assert.Equal("invalid_grant", Error(again));
    }

    [Fact]
    public async Task Staff_by_their_domain_take_an_address_grant_made_for_them_since_as_they_sign_in_again()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), staff: true);
        var ada = await UserAsync(app, "ada.staff@corp.example.test", "Correct-horse-53");
        await ConfirmedAsync(app, ada, "ada.staff@corp.example.test");
        var byDomain = await StaffGrantAsync(app, "staff.grant_domain", new { domain = "corp.example.test" });
        using var http = Client(app);
        await PasswordAsync(http, "ada.staff@corp.example.test", "Correct-horse-53");
        var first = await WhoAsync(http, await AuthorizedAsync(http, "admin"));

        var byAddress = await StaffGrantAsync(app, "staff.grant", new { address = "ada.staff@corp.example.test" });
        await AuthorizedAsync(http, "admin");
        await StaffRevokedAsync(app, byDomain.Id);
        var listed = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ListStaff(), PlatformAdmin, Ct)).Value;

        Assert.Equal((StaffTarget.Domain, "CORP.EXAMPLE.TEST", StaffTarget.Address), (byDomain.Target, byDomain.To, byAddress.Target));
        Assert.Equal(("StaffMember", ada), (first.Kind, first.Subject));
        Assert.Equal([ada], listed.Single(g => g.Id == byAddress.Id).Subjects);
    }
}
