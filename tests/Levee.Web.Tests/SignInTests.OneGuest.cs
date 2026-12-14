using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// A browser's first guest is one, however many of its forms start it at once; a sign-out sent while the browser still
/// presents a session that moved on ends what it moved to; a sign-out's revocation is asked again until the provider
/// acknowledges it, whether or not the browser comes back.
/// </summary>
public sealed partial class SignInTests
{
    private string Browser => $"{_web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name}=the-browsers";

    private string RenderedNow => Guid.CreateVersion7(_time.GetUtcNow()).ToString();

    [Fact]
    public async Task Two_first_forms_from_one_browser_at_once_make_one_guest_the_second_told_to_try_again_before_any_write()
    {
        var held = new TaskCompletionSource();
        var guests = Guests;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal))
            {
                await held.Task;
            }
            return await guests(form);
        };
        await WebAsync(services: s => s.AddAntiforgery());
        var (first, second) = (RenderedNow, RenderedNow);

        var making = SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: first);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        using var meanwhile = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: second);
        held.SetResult();
        using var made = await making;
        // The first's answer lost on its way: the second form, sent again, is that guest.
        using var again = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: second);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, meanwhile.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await meanwhile.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(Credential(made), Credential(again));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal(["g1", "g1"], _notes.Order());
    }

    [Fact]
    public async Task A_form_sent_before_the_browser_had_its_guest_is_told_to_try_again_and_a_page_rendered_after_it_lost_it_starts_anew()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var stale = RenderedNow;
        _time.Advance(TimeSpan.FromSeconds(1));

        using var made = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
        _time.Advance(TimeSpan.FromSeconds(1));
        using var presented = await SendAsync("/caller", $"{Browser}; {Kept(made)}");
        _time.Advance(TimeSpan.FromSeconds(1));
        using var late = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: stale);
        // Rendered later than any two replicas' clocks can disagree by.
        _time.Advance(WebSessions.ClockSkew + TimeSpan.FromSeconds(1));
        using var anew = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);

        Assert.Equal("Guest", await presented.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.False(late.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, anew.StatusCode);
        Assert.NotEqual(Credential(made), Credential(anew));
        Assert.Equal(["g1", "g2"], _notes.Order());
    }

    [Fact]
    public async Task A_sign_out_sent_while_the_browser_still_presents_a_session_that_moved_ends_its_unpresented_successor()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(person);

        Assert.Equal("none", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_stale_sign_out_presenting_a_moved_session_keeps_the_successor_the_browser_presented_first()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var before = jar.Header;
        jar.Apply(person);
        Assert.Equal("Person", await CallerAsync(jar.Header));

        using (await SendAsync("/leave", before, method: HttpMethod.Post))
        {
        }

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_outs_token_the_provider_couldnt_revoke_is_revoked_by_the_store_with_the_browser_never_back()
    {
        var reachable = false;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal)
            ? new HttpResponseMessage(reachable ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/anyone", cookie))
        {
        }

        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        var kept = await StateAsync(cookie);
        reachable = true;
        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.True(RevokesAsked("first-refresh") >= 2);
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }
}
