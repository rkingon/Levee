using System.Net;
using System.Text;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>An explicit sign-out against a sign-in carrying the browser's guest that's under way: the sign-out wins, whatever it read.</summary>
public sealed partial class SignInTests
{
    private static HttpResponseMessage Merged() =>
        new(HttpStatusCode.OK) { Content = new StringContent("""{"merged":true}""", Encoding.UTF8, "application/json") };

    /// <summary>The person's sessions the store holds live: none, where a sign-out won.</summary>
    private int PeopleKept() => _sessions!.Kept().Count(r => _web!.Services.GetRequiredService<WebSessions>().Open(r) is { Ticket: { } ticket }
        && TicketSerializer.Default.Deserialize(ticket)?.Principal.FindFirst("sub")?.Value == "pat");

    [Fact]
    public async Task A_sign_out_that_read_the_guest_before_its_sign_ins_mark_ends_it_and_the_sign_in_writes_nothing()
    {
        var guests = Guests;
        TaskCompletionSource read = new(), released = new();
        Task<HttpResponseMessage>? leaving = null;
        _provider = async form =>
        {
            if (form.Contains("transfer=", StringComparison.Ordinal))
            {
                // The callback marked the guest's session and asks for its merge: the sign-out that read it before goes on now.
                released.SetResult();
                await leaving!.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Merged();
            }
            return await guests(form);
        };
        await WebAsync();
        var jar = new Jar();
        jar.Apply(await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow));
        var (state, given) = await ChallengedAsync(LeveeSignIn.SignInPath + "?returnUrl=%2Fme", cookie: jar.Header);
        var first = true;
        _sessions!.BeforeWrite = async () =>
        {
            if (first)
            {
                first = false;
                read.SetResult();
                await released.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }
        };
        leaving = SendAsync("/leave", jar.Header, method: HttpMethod.Post);
        await read.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var answered = await PersonCallbackAsync(state, $"{jar.Header}; {given}");
        jar.Apply(await leaving);

        Assert.DoesNotContain(".Levee.Session", Kept(answered), StringComparison.Ordinal);
        Assert.Equal("none", await CallerAsync(jar.Header));
        Assert.Equal(0, PeopleKept());
    }

    [Fact]
    public async Task A_sign_out_between_a_sign_ins_new_session_and_its_move_leaves_that_session_no_ones()
    {
        var guests = Guests;
        var jar = new Jar();
        var (writes, signingOut) = (0, false);
        _provider = async form =>
        {
            if (form.Contains("transfer=", StringComparison.Ordinal))
            {
                // The merge answered: the callback writes the person's session, then moves the guest's to it; the browser signs out
                // between the two.
                _sessions!.BeforeWrite = async () =>
                {
                    if (!signingOut && ++writes == 2)
                    {
                        signingOut = true;
                        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
                    }
                };
                return Merged();
            }
            return await guests(form);
        };
        await WebAsync();
        jar.Apply(await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow));
        var (state, given) = await ChallengedAsync(LeveeSignIn.SignInPath + "?returnUrl=%2Fme", cookie: jar.Header);

        var answered = await PersonCallbackAsync(state, $"{jar.Header}; {given}");

        Assert.True(signingOut);
        Assert.DoesNotContain(".Levee.Session", Kept(answered), StringComparison.Ordinal);
        Assert.Equal("none", await CallerAsync(jar.Header));
        Assert.Equal(0, PeopleKept());
    }
}
