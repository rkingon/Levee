using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest's sessions end as they're asked to, never waiting on a move of the guest: a move begins only over a session not
/// ended, and one begun goes on.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The web's backchannel, its next refresh answered as if it arrived <see cref="By"/> later on the web's clock.</summary>
    private sealed class LateRefresh(HttpMessageHandler inner, FakeTimeProvider clock) : DelegatingHandler(inner)
    {
        public TimeSpan? By { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var refresh = request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal)
                && (await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("grant_type=refresh_token", StringComparison.Ordinal);
            var answer = await base.SendAsync(request, cancellationToken);
            if (refresh && By is { } by)
            {
                By = null;
                clock.Advance(by);
            }
            return answer;
        }
    }

    [Fact]
    public async Task A_webs_guest_whose_refresh_is_answered_after_its_token_expired_is_refused_once_and_goes_on_as_the_same_guest()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        LateRefresh? late = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", services: s => s.AddSingleton<TimeProvider>(clock),
            backchannel: h => late = new LateRefresh(h, clock));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var guest = await SubjectAsync(host, (await StartAsync(browser)).Token);
        clock.Advance(TimeSpan.FromMinutes(6));
        late!.By = TimeSpan.FromHours(2);

        using var refused = await browser.GetAsync("https://web.test/caller", Ct);
        var after = await browser.GetStringAsync("https://web.test/caller", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("Guest", after);
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
    }

    /// <summary>The provider's end of a guest's session, as a web asks for it.</summary>
    private static async Task<(HttpStatusCode Status, string Answer)> EndAsync(HttpClient http, string idToken, string client = "funnel")
    {
        var form = new Dictionary<string, string> { ["client_id"] = client, ["client_secret"] = client + "-secret", ["id_token"] = idToken };
        using var response = await http.PostAsync(GuestMerges.EndPath, new FormUrlEncodedContent(form), Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (response.StatusCode, body.TryGetProperty("error", out var error) ? error.GetString()! : body.GetProperty("ended").ToString());
    }

    [Fact]
    public async Task A_guests_sign_out_or_revocation_while_its_move_is_under_way_ends_its_session_at_once()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var member = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var api = Client(app);
        var (_, web) = await WebGuestAsync(api);
        var subject = await SubjectOfAsync(api, web);
        using var native = Client(app);
        var nativeTokens = (await GuestGrantAsync(native)).Body;
        var nativeSubject = await SubjectOfAsync(native, nativeTokens);
        await BegunMoveAsync(app, subject, member, client: "funnel");
        await BegunMoveAsync(app, nativeSubject, member);

        var signedOut = await EndAsync(api, web.GetProperty("id_token").GetString()!);
        using var revoked = await native.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = nativeTokens.GetProperty("refresh_token").GetString()!, ["token_type_hint"] = "refresh_token", ["client_id"] = "app",
        }), Ct);

        Assert.Equal((HttpStatusCode.OK, "True"), signedOut);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{subject}'"));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{nativeSubject}'"));
        Assert.Equal(["moving"], await MovesAsync(app, subject));
    }
}
