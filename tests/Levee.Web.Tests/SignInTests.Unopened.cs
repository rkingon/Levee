using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Web.Tests;

/// <summary>
/// A replica whose key ring isn't refreshed yet reads records it can't open: it writes over none that may hold what it can't
/// see (a ticket to end, tokens queued to revoke), so a replica that opens them finds them as they were.
/// </summary>
public sealed partial class SignInTests
{
    private Func<string, Task<HttpResponseMessage>> RevokingDown(Func<bool> down) => form => Task.FromResult(
        form.Contains("token_type_hint", StringComparison.Ordinal) && down() ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage(HttpStatusCode.OK));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_out_on_a_replica_that_cant_open_the_record_is_refused_and_drops_nothing_it_holds(bool signedOutFirst)
    {
        var down = true;
        _provider = RevokingDown(() => Volatile.Read(ref down));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        if (signedOutFirst)
        {
            // Its token queued: the provider didn't acknowledge revoking it.
            using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
            {
            }
        }
        _sessions!.Garbled = true;

        using var refused = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        _sessions.Garbled = false;
        var kept = await StateAsync(cookie);
        Volatile.Write(ref down, false);
        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        if (signedOutFirst)
        {
            Assert.Equal((null, WebSessions.SignedOut), (kept!.Ticket, kept.Ended));
            Assert.Equal(["first-refresh"], kept.Unrevoked);
        }
        else
        {
            Assert.NotNull(kept!.Ticket);
        }
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
    }

    [Fact]
    public async Task A_sign_in_from_a_record_queued_to_revoke_that_this_replica_cant_open_writes_nothing()
    {
        _provider = RevokingDown(() => true);
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        var before = _sessions!.Keys;
        _sessions.Garbled = true;

        // Its challenge began over a record it couldn't open either: bound to none.
        var answered = await SignInFromAsync(cookie, epoch: WebSessions.Absent, begins: false);
        _sessions.Garbled = false;

        Assert.Empty(answered);
        Assert.Equal(before.Order(), _sessions.Keys.Order());
        Assert.Equal(["first-refresh"], (await StateAsync(cookie))!.Unrevoked);
    }

    [Fact]
    public async Task A_recovery_over_a_successor_queued_to_revoke_that_this_replica_cant_open_takes_nothing_over()
    {
        _provider = RevokingDown(() => true);
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        // A sign-in from it, its answer lost: the successor carries the queued token, and the browser never presented it.
        var before = _sessions!.Keys;
        var lost = await SignInFromAsync(cookie);
        var successor = _sessions.Keys.Except(before).Single();
        var epoch = (await StateAsync(cookie))!.Epoch;
        _sessions.GarbledKey = key => key == successor;

        await SignInFromAsync(cookie, epoch, begins: false);
        _sessions.GarbledKey = null;

        var jar = new Jar();
        jar.Apply(lost);
        Assert.Equal(["first-refresh"], (await StateAsync(jar.Header))!.Unrevoked);
    }

    [Fact]
    public async Task A_sign_out_whose_unpresented_successor_this_replica_cant_open_is_refused_and_ends_it_once_one_can()
    {
        _provider = RevokingDown(() => false);
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromSeconds(1));
        // A sign-in from it, its answer not yet arrived: the browser still presents the session it moved on from.
        var before = _sessions!.Keys;
        var person = new Jar();
        person.Apply(await SignInFromAsync(cookie));
        var successor = _sessions.Keys.Except(before).Single();
        _sessions.GarbledKey = key => key == successor;

        using var refused = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        _sessions.GarbledKey = null;
        var kept = await StateAsync(cookie);
        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.NotNull(kept!.MovedTo);
        // Its answer, arriving after the browser signed out, signs no one in.
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync("/me", person.Header)).StatusCode);
    }
}
