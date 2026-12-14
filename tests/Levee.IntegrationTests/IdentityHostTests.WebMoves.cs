using System.Net;
using System.Text.Json;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's merge, the one way a guest's work moves: each transfer its own move, settled by the app's claim, begun only for a
/// web registered to take it, and answered alike however often it's asked.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// A web's transfer refused for one person, its answer lost, and asked again once the web signed someone else in: that
    /// person's own move, merged on its own merits, never told the live guest is gone.
    /// </summary>
    [Fact]
    public async Task A_web_transfer_refused_for_one_person_and_asked_again_for_another_is_that_persons_own_move()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var ada = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var bea = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var transfer = NewTransfer();

        Outbox.RefusingWork[guest] = true;
        (HttpStatusCode, string) refused;
        try
        {
            refused = await MergeAsync(api, ada, guestToken, guest, transfer, since);
        }
        finally
        {
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        var again = await MergeAsync(api, bea, guestToken, guest, transfer, since);

        Assert.Equal((HttpStatusCode.Conflict, "guest_refused"), refused);
        Assert.Equal((HttpStatusCode.OK, "True"), again);
        Assert.Equal(["abandoned", "done"], await MovesAsync(host, guest));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{await SubjectAsync(host, bea)}"]);
    }

    /// <summary>The web's backchannel, each refresh it sent kept: the refresh token and the session it named.</summary>
    private sealed class RefreshesSent(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Token, string Session)> Sent { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal) && request.Content is { } content
                && HttpUtility.ParseQueryString(await content.ReadAsStringAsync(cancellationToken)) is { } form && form["grant_type"] == "refresh_token")
            {
                Sent.Enqueue((form["refresh_token"]!, form["levee_session"]!));
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// A web over the provider's own session store whose clock runs ahead of the provider's signs its session out all the same:
    /// the sign-in ends with the write, its access token refused and its last refresh, answered alike before, refused after.
    /// </summary>
    [Fact]
    public async Task A_webs_sign_out_over_the_providers_store_from_a_clock_ahead_of_it_ends_the_sign_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        RefreshesSent? refreshes = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "funnel", backchannel: h => refreshes = new RefreshesSent(h),
            services: s => s.AddSingleton<TimeProvider>(new ShiftedTime { Shift = TimeSpan.FromSeconds(20) }));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var api = Client(host);
        var guest = await StartedAsync(host, browser);
        var access = await AccessAsync(browser);
        var (refresh, session) = refreshes!.Sent.Last();
        Task<JsonElement> ReplayAsync() => TokenAsync(api, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", "funnel"),
            ("client_secret", "funnel-secret"), ("levee_session", session));
        var alike = await ReplayAsync();

        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        var replayed = await ReplayAsync();

        Assert.Equal(access, alike.GetProperty("access_token").GetString());
        Assert.Equal("no one", await left.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{guest}'"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, access)).Status);
        Assert.False(replayed.TryGetProperty("access_token", out _), replayed.ToString());
    }

    /// <summary>
    /// A transfer recorded while its guest was live (its merge then raced by another transfer's), asked again once that one moved
    /// the guest: gone, kept so, and answered so to every asker; a guest's session ended before is that, whatever became of the guest.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_whose_guest_another_moved_answers_gone_to_every_asker_and_one_whose_session_ended_first_ended(bool endedFirst)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (_, body) = await WebGuestAsync(api);
        var guest = await SubjectOfAsync(api, body);
        var since = Now();
        var (ada, bea) = (Access(await CodeSignInAsync(Client(host), Address(), client: "funnel")), Access(await CodeSignInAsync(Client(host), Address(), client: "funnel")));
        var second = NewTransfer();
        await RecordedAsync(host, guest, body, await SubjectAsync(host, bea), second);

        var moved = await MergeAsync(api, ada, Access(body), guest, NewTransfer(), since);
        if (endedFirst)
        {
            Assert.Equal((HttpStatusCode.OK, "True"), await EndAsync(api, body.GetProperty("id_token").GetString()!));
        }
        var answered = await MergeAsync(api, bea, Access(body), guest, second, since);
        var again = await MergeAsync(api, bea, Access(body), guest, second, since);

        Assert.Equal((HttpStatusCode.OK, "True"), moved);
        var expected = endedFirst ? (HttpStatusCode.Conflict, "guest_ended") : (HttpStatusCode.Conflict, "guest_gone");
        Assert.Equal(expected, answered);
        Assert.Equal(expected, again);
        Assert.Contains(endedFirst ? "cancelled" : "gone", await MovesAsync(host, guest));
    }

    /// <summary>
    /// A transfer whose web stopped being registered for guests after it was recorded: refused as it would begin, nothing consumed,
    /// so once the web is registered again the same transfer merges.
    /// </summary>
    [Fact]
    public async Task A_transfer_whose_web_isnt_registered_for_guests_when_it_begins_moves_nothing_until_it_is_again()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (_, body) = await WebGuestAsync(api);
        var guest = await SubjectOfAsync(api, body);
        var since = Now();
        var bea = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var transfer = NewTransfer();
        var id = await RecordedAsync(host, guest, body, await SubjectAsync(host, bea), transfer);
        async Task RegisteredAsync(bool guests)
        {
            await using var source = NpgsqlDataSource.Create(db.Owner);
            await LeveeIdentitySetup.WebClientAsync(source, "funnel", "funnel-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests, Ct);
        }

        await RegisteredAsync(guests: false);
        Levee.Identity.Moved refused;
        using (var scope = host.Services.CreateScope())
        {
            refused = await scope.ServiceProvider.GetRequiredService<GuestMoves>().MoveAsync(id, Ct);
        }
        var held = await MovesAsync(host, guest);
        await RegisteredAsync(guests: true);
        var merged = await MergeAsync(api, bea, Access(body), guest, transfer, since);

        Assert.Equal(Levee.Identity.Moved.Unregistered, refused);
        Assert.Equal(["pending"], held);
        Assert.Equal((HttpStatusCode.OK, "True"), merged);
        Assert.Equal(["done"], await MovesAsync(host, guest));
    }

    [Fact]
    public async Task A_transfer_whose_web_isnt_registered_is_told_so_before_what_became_of_its_guest()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (_, body) = await WebGuestAsync(api);
        var guest = await SubjectOfAsync(api, body);
        var since = Now();
        var (ada, bea) = (Access(await CodeSignInAsync(Client(host), Address(), client: "funnel")), Access(await CodeSignInAsync(Client(host), Address(), client: "funnel")));
        var id = await RecordedAsync(host, guest, body, await SubjectAsync(host, bea), NewTransfer());
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, ada, Access(body), guest, NewTransfer(), since));
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "funnel", "funnel-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: false, Ct);
        }

        Levee.Identity.Moved refused;
        using (var scope = host.Services.CreateScope())
        {
            refused = await scope.ServiceProvider.GetRequiredService<GuestMoves>().MoveAsync(id, Ct);
        }

        Assert.Equal(Levee.Identity.Moved.Unregistered, refused);
        Assert.Equal(["done", "pending"], (await MovesAsync(host, guest)).Order(StringComparer.Ordinal));
    }

    /// <summary>A transfer of <paramref name="guest"/> into <paramref name="member"/> recorded as the funnel's merge records it, and not begun.</summary>
    private static async Task<string> RecordedAsync(WebApplication host, string guest, JsonElement guestTokens, string member, string transfer)
    {
        using var scope = host.Services.CreateScope();
        var id = GuestMoveStore.Keyed("web", "funnel\n" + transfer + "\n" + member);
        await scope.ServiceProvider.GetRequiredService<GuestMoveStore>().RecordAsync(new GuestMove(id, guest, IdClaims(guestTokens).GetProperty("sid").GetString()!,
            member, "funnel", null, GuestMove.Pending, DateTimeOffset.UtcNow.AddMinutes(30)), Ct);
        return id;
    }
}
