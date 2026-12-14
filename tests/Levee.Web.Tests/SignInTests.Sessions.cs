using System.Net;
using System.Text;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A web over a provider that may not answer one refresh token twice alike (any but Levee.Identity), its sessions in a store
/// of its own: a refresh token goes to the provider from one replica at a time, and one whose answer may have been lost is
/// never sent again.
/// </summary>
public sealed partial class SignInTests
{
    /// <summary>The browser's session as the store holds it for <paramref name="cookie"/>, changed by <paramref name="change"/>, as another replica would.</summary>
    private async Task ChangeAsync(string cookie, Func<SessionState, SessionState?> change)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        Assert.NotNull(await sessions.UpdateAsync(http, session.Selected!, change));
    }

    [Fact]
    public async Task A_refresh_whose_answer_may_have_been_lost_is_never_sent_again_the_session_holds_while_its_token_does_then_ends()
    {
        _provider = _ => throw new TaskCanceledException("The provider took too long.");
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        using var unanswered = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(TimeSpan.FromMinutes(1));
        using var held = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(TimeSpan.FromMinutes(9));
        using var past = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal("first-access", await unanswered.Content.ReadAsStringAsync(Ct));
        Assert.Equal("first-access", await held.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, past.StatusCode);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task A_refresh_another_replica_holds_is_waited_for_and_once_it_lapses_unpublished_is_never_sent_again()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(16));
        var now = _time.GetUtcNow();
        await ChangeAsync(cookie, s => s with { Refreshing = new("another-replica", now + WebSessions.ClaimFor) });

        // Its token expired: it waits for the other replica's refresh, which never comes. Past the claim, the other replica may
        // have redeemed the refresh token, so it isn't sent again, and with its token expired the session ends.
        using var waited = await WhileTimePassesAsync(SendAsync("/anyone", cookie, htmx: true));
        using var after = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal(HttpStatusCode.Unauthorized, waited.StatusCode);
        Assert.True(_time.GetUtcNow() >= now + WebSessions.ClaimFor);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_refresh_another_replica_publishes_while_this_one_waits_is_what_this_request_goes_on_with()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(16));
        var now = _time.GetUtcNow();
        await ChangeAsync(cookie, s => s with { Refreshing = new("another-replica", now + WebSessions.ClaimFor) });

        var waiting = SendAsync("/anyone", cookie, htmx: true);
        await Task.Delay(50, Ct);
        await ChangeAsync(cookie, s =>
        {
            var ticket = Microsoft.AspNetCore.Authentication.TicketSerializer.Default.Deserialize(s.Ticket!)!;
            ticket.Properties.UpdateTokenValue("access_token", "published-access");
            ticket.Properties.UpdateTokenValue("expires_at", now.AddMinutes(15).ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            return s with { Ticket = Microsoft.AspNetCore.Authentication.TicketSerializer.Default.Serialize(ticket), Generation = s.Generation + 1, Refreshing = null };
        });
        using var answer = await WhileTimePassesAsync(waiting);

        Assert.Equal("published-access", await answer.Content.ReadAsStringAsync(Ct));
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_from_a_session_moved_on_takes_its_successors_place_only_if_the_browser_never_had_it(bool presented)
    {
        _provider = form => Task.FromResult(form.Contains("revoke", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK) : GuestAnswer());
        await WebAsync();
        var before = await SessionAsync(TimeSpan.FromMinutes(15));
        var successor = await SessionAsync(TimeSpan.FromMinutes(15), "successor-refresh", ("levee_caller", "person"));
        var to = await IdAsync(successor);
        // A sign-in moved this session on, its answer lost on the way to the browser, or delivered and used.
        await ChangeAsync(before, s => s with { MovedTo = to, Ticket = null });
        if (presented)
        {
            using var used = await SendAsync("/caller", successor);
        }
        else
        {
            // Reading its id was a presentation too: as the browser never had it.
            await ChangeAsync(successor, s => s with { Seen = false });
        }

        using var started = await SendAsync("/start", before, method: HttpMethod.Post);
        using var successorAfter = await SendAsync("/caller", successor);

        if (presented)
        {
            // A request carrying the credential before one the browser has is stale: it takes nothing.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, started.StatusCode);
            Assert.Equal("Person", await successorAfter.Content.ReadAsStringAsync(Ct));
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            Assert.Contains(started.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal) && !c.Contains("expires=", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("none", await successorAfter.Content.ReadAsStringAsync(Ct));
        }
    }

    private async Task<string> IdAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        return (await WebSessions.Of(http).LoadAsync(http)).Selected!.Id;
    }

    [Fact]
    public async Task A_sign_out_of_a_session_already_ended_refuses_the_sign_in_its_end_started()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using var ended = await SendAsync("/anyone", cookie, htmx: true);
        var endedEpoch = await EpochAsync(cookie);
        // The browser no one by now, its endpoint's sign-out reached.
        _time.Advance(WebSessions.EndedFor);

        using var left = await SendAsync("/leave", cookie, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, left.StatusCode);
        Assert.NotEqual(endedEpoch, await EpochAsync(cookie));
    }

    private async Task<string> EpochAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        return (await WebSessions.Of(http).LoadAsync(http)).State!.Epoch;
    }
}
