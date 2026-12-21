using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A web that signs people in only on its own page (<c>o.Paths.SignIn = null</c>): no provider sign-in mapped, and everywhere
/// Levee would send a browser there it goes to the app's page (<see cref="LeveeWebPaths.SignInAgain"/>), a guest's move still
/// to be answered finished by the page's first-party sign-in.
/// </summary>
public sealed partial class SignInTests
{
    private static readonly (string, string)[] GuestClaims = [("levee_caller", "guest"), ("sid", "s1"), ("levee_web_guest", "web")];

    private string? _mergeAsked;

    /// <summary>The provider's first-party steps and its merge, the merge's form kept; a refresh of the session the test began answered by <paramref name="firstRefresh"/>.</summary>
    private Func<string, Task<HttpResponseMessage>> FirstPartyOnlyProvider(Func<HttpResponseMessage> firstRefresh, Func<HttpResponseMessage>? merge = null)
    {
        var steps = FirstPartySteps(() => { });
        return form => form.Contains("refresh_token=first-refresh", StringComparison.Ordinal) ? Task.FromResult(firstRefresh())
            : form.Contains("grant_type=refresh_token", StringComparison.Ordinal) ? Task.FromResult(Tokens("person-access", "person-refresh", 900))
            : form.Contains("person_token=", StringComparison.Ordinal) ? Task.FromResult(MergeAsked(form, merge))
            : steps(form);
    }

    private HttpResponseMessage MergeAsked(string form, Func<HttpResponseMessage>? merge)
    {
        _mergeAsked = form;
        return merge?.Invoke() ?? Json("""{"merged":true}""");
    }

    private Task<WebApplication> FirstPartyOnlyWebAsync(string? pathBase = null) => AppsPageWebAsync(pathBase: pathBase, firstPartyOnly: true,
        oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge");

    [Fact]
    public async Task A_web_with_no_sign_in_of_its_providers_maps_none_and_sends_an_ended_session_to_its_own_page()
    {
        _provider = _ => Task.FromResult(Refused());
        await FirstPartyOnlyWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var signIn = await SendAsync("/app/sign-in?returnUrl=%2Fapp%2Fanyone", cookie: null);
        using var ended = await WhileTimePassesAsync(SendAsync("/app/anyone?tab=2", cookie));
        using var page = await SendAsync(ended.Headers.Location!.OriginalString, cookie);
        using var signOut = await SendAsync("/app/sign-out", cookie: null);
        using var guest = await SendAsync("/app/guest?returnUrl=%2Fapp%2Fdrafts", cookie: null);
        using var unreadable = await SendAsync("/app/sign-in/continue?state=spent", cookie: null);

        Assert.Equal(HttpStatusCode.NotFound, signIn.StatusCode);
        Assert.Equal("/app/again?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", ended.Headers.Location!.OriginalString);
        Assert.Equal((HttpStatusCode.OK, "no one back to /app/anyone?tab=2"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        // A guest is still the provider's to make, with no page.
        Assert.StartsWith("https://identity.test/connect/authorize", guest.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains($"{LeveeSignIn.GuestParameter}=1", guest.Headers.Location!.Query, StringComparison.Ordinal);
        // A same-site step that can't be read starts again where the web signs in: its own page.
        Assert.Equal("/app/again", unreadable.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_no_ones_htmx_refused_as_unauthenticated_on_a_web_with_no_sign_in_of_its_providers_goes_to_its_own_page()
    {
        await FirstPartyOnlyWebAsync(pathBase: "/app");

        using var anyone = await SendAsync("/app/unauthenticated", cookie: null, htmx: true);

        Assert.Equal("/app/again?returnUrl=%2Fapp%2F", anyone.Headers.GetValues("HX-Redirect").Single());
    }

    [Fact]
    public async Task A_web_with_no_sign_in_of_its_providers_and_no_page_of_its_own_is_refused_as_it_maps_its_sign_in()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(services: s => s.PostConfigure<LeveeWebOptions>(o => o.Paths.SignIn = null)));

        Assert.StartsWith("This web maps no sign-in of its provider's (LeveeWebPaths.SignIn is null) and names no sign-in page of its own", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name the page the web signs people in on where it composes, builder.Services.AddLeveeWeb(o => { o.Paths.SignIn = null; "
            + "o.Paths.SignInAgain = \"/<your-sign-in-page>\"; })", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_with_no_sign_in_of_its_providers_and_an_unset_one_at_its_root_never_admits_the_root_as_its_sign_in()
    {
        _provider = _ => Task.FromResult(Refused());
        await FirstPartyOnlyWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        // The mount's own root, whose path is empty, as an unset path would be.
        using var root = await WhileTimePassesAsync(SendAsync("/app", cookie));

        Assert.Equal("/app/again?returnUrl=%2Fapp", root.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_ended_guests_transfer_still_to_be_answered_is_recovered_on_the_apps_own_page_whose_first_party_sign_in_carries_it()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(Refused);
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        using (await WhileTimePassesAsync(SendAsync("/anyone", cookie)))
        {
        }
        var jar = new Jar();
        jar.Put(cookie);

        using var guest = await SendAsync("/guest?returnUrl=%2Fdrafts", jar.Header);
        using var sent = await PostCancellableAsync($"{AppsPage}?step=send", jar.Header, Ct);
        jar.Apply(sent);
        using var signedIn = await PostCancellableAsync($"{AppsPage}/verify", jar.Header, Ct);
        jar.Apply(signedIn);

        Assert.Equal("/again?returnUrl=%2Fdrafts", guest.Headers.Location!.OriginalString);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sent.StatusCode, signedIn.StatusCode));
        Assert.Equal("signed-in", await _handled.Task.WaitAsync(Ct));
        Assert.Contains($"transfer={PendingTransfer}", _mergeAsked, StringComparison.Ordinal);
        Assert.Contains("guest=ada", _mergeAsked, StringComparison.Ordinal);
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task An_ended_guests_transfer_the_provider_never_recorded_is_answered_as_unavailable_on_the_page_as_through_the_providers_sign_in()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        // With no guest credential to prove it by, the provider can't begin a move it has no record of for a guest still live.
        _provider = FirstPartyOnlyProvider(Refused, merge: () => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"error":"guest_unproved"}""", System.Text.Encoding.UTF8, "application/json"),
        });
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        using (await WhileTimePassesAsync(SendAsync("/anyone", cookie)))
        {
        }
        var jar = new Jar();
        jar.Put(cookie);

        using var sent = await PostCancellableAsync($"{AppsPage}?step=send", jar.Header, Ct);
        jar.Apply(sent);
        using var unavailable = await PostCancellableAsync($"{AppsPage}/verify", jar.Header, Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable), (sent.StatusCode, unavailable.StatusCode));
        Assert.Equal(LeveeErrors.SignInUnavailable, await _handled.Task.WaitAsync(Ct));
        Assert.DoesNotContain("guest_token=", _mergeAsked, StringComparison.Ordinal);
        // Kept for the next sign-in to carry: never a person signed in over the guest's work.
        Assert.Equal(PendingTransfer, (await ReferenceAsync(jar.Header))?.Transfer);
    }

    [Fact]
    public async Task A_guests_move_still_to_be_answered_while_its_refresh_waits_on_it_is_finished_on_the_apps_own_page()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));
        var jar = new Jar();
        jar.Put(cookie);

        using var elsewhere = await WhileTimePassesAsync(SendAsync("/anyone", jar.Header));
        using var sent = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}?step=send", jar.Header, Ct));
        jar.Apply(sent);
        using var signedIn = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", jar.Header, Ct));
        jar.Apply(signedIn);
        using var me = await SendAsync("/anyone", jar.Header);
        // The page sends the person on through the guest start, which sends anyone signed in straight back.
        using var back = await SendAsync("/guest?returnUrl=%2Fanyone%3Ftab%3D2", jar.Header);
        using var outside = await SendAsync("/guest?returnUrl=%2F%2Fevil.test%2F", jar.Header);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, elsewhere.StatusCode);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sent.StatusCode, signedIn.StatusCode));
        Assert.Equal("signed-in", await _handled.Task.WaitAsync(Ct));
        Assert.Contains($"transfer={PendingTransfer}", _mergeAsked, StringComparison.Ordinal);
        Assert.Equal("person-access", await me.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("/anyone?tab=2", "/"), (back.Headers.Location!.OriginalString, outside.Headers.Location!.OriginalString));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public async Task A_session_store_that_cant_be_written_is_no_guests_move_to_finish_and_the_apps_own_steps_are_refused(int minutes)
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(minutes));
        // Read, never written: the refresh's claim fails, its access token still good or not, the guest's move still readable.
        _sessions!.BeforeWrite = () => throw new InvalidOperationException("The session store couldn't be asked.");

        using var page = await PostCancellableAsync(AppsPage, cookie, Ct);
        using var step = await PostCancellableAsync($"{AppsPage}/verify", cookie, Ct);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable), (page.StatusCode, step.StatusCode));
        Assert.Equal(0, _ran);
        Assert.Equal(0, RefreshesAsked);
    }

    [Fact]
    public async Task A_guests_refresh_whose_claim_took_the_providers_time_to_write_is_no_move_to_finish_and_the_apps_own_steps_are_refused()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));
        var slow = new TaskCompletionSource();
        var writing = new TaskCompletionSource();
        _sessions!.BeforeWrite = () =>
        {
            writing.TrySetResult();
            return slow.Task;
        };

        var stepping = PostCancellableAsync($"{AppsPage}/verify", cookie, Ct);
        await writing.Task.WaitAsync(Ct);
        _time.Advance(WebSessions.ClaimFor - TimeSpan.FromSeconds(1));
        _sessions.BeforeWrite = null;
        slow.SetResult();
        using var step = await stepping;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, step.StatusCode);
        Assert.Equal(0, _ran);
        Assert.Equal(0, RefreshesAsked);
    }

    [Fact]
    public async Task A_guests_refresh_whose_claim_cant_be_read_back_once_the_provider_left_it_is_no_move_to_finish_and_the_apps_own_steps_are_refused()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() =>
        {
            // Its key ring not yet refreshed on this replica, as the claim is released.
            _sessions!.Garbled = true;
            return Answered(HttpStatusCode.BadRequest, "temporarily_unavailable");
        });
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var step = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", cookie, Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, step.StatusCode);
        Assert.Equal(0, _ran);
        Assert.Equal(1, RefreshesAsked);
    }

    [Fact]
    public async Task A_guest_signed_out_in_another_tab_while_its_refresh_was_asked_is_no_move_to_finish_and_the_apps_own_steps_are_refused()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        string cookie = null!;
        object? signedOut = null;
        var steps = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        _provider = async form =>
        {
            if (form.Contains("refresh_token=first-refresh", StringComparison.Ordinal))
            {
                await using var scope = _web!.Services.CreateAsyncScope();
                var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
                http.Request.Headers.Cookie = cookie;
                signedOut = await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut);
            }
            return await steps(form);
        };
        await FirstPartyOnlyWebAsync();
        cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var step = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", cookie, Ct));

        Assert.NotNull(signedOut);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, step.StatusCode);
        Assert.Equal(0, _ran);
        Assert.Equal(1, RefreshesAsked);
    }

    [Fact]
    public async Task A_guests_refresh_with_no_token_endpoint_to_ask_is_no_move_to_finish_and_the_apps_own_steps_are_refused()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await AppsPageWebAsync(firstPartyOnly: true, oidc: o =>
        {
            o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge";
            o.Configuration.TokenEndpoint = null;
        });
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var step = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", cookie, Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, step.StatusCode);
        Assert.Equal(0, _ran);
        Assert.Equal(0, RefreshesAsked);
    }

    [Fact]
    public async Task A_guests_refresh_another_replica_holds_is_no_move_to_finish_until_its_own_is_left_unanswered()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));
        await ClaimAsync(cookie, new RefreshClaim("another-replica", _time.GetUtcNow() + SessionRefreshes.Lifetime));

        using var waited = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", cookie, Ct));
        await ClaimAsync(cookie, null);
        using var asked = await WhileTimePassesAsync(PostCancellableAsync(AppsPage, cookie, Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, waited.StatusCode);
        Assert.Equal((HttpStatusCode.OK, "posted as no one"), (asked.StatusCode, await asked.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(1, _ran);
        Assert.Equal(1, RefreshesAsked);
    }

    /// <summary>The session's refresh claimed as <paramref name="claim"/>, another replica's, or released.</summary>
    private async Task ClaimAsync(string cookie, RefreshClaim? claim)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var credential = (await sessions.LoadAsync(http)).Selected!;
        Assert.True((await sessions.UpdateAsync(credential, null, s => s with { Refreshing = claim }, Ct)).Written);
    }

    [Fact]
    public async Task A_guests_refresh_left_unanswered_with_no_move_of_it_to_finish_leaves_the_apps_own_steps_refused()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var step = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", cookie, Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, step.StatusCode);
        Assert.Equal(0, _ran);
    }

    [Fact]
    public async Task A_guests_move_the_provider_refuses_on_the_apps_own_page_leaves_the_guest_as_it_was()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"),
            merge: () => new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("""{"error":"guest_refused"}""", System.Text.Encoding.UTF8, "application/json") });
        await FirstPartyOnlyWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));
        var jar = new Jar();
        jar.Put(cookie);

        using var sent = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}?step=send", jar.Header, Ct));
        jar.Apply(sent);
        using var refused = await WhileTimePassesAsync(PostCancellableAsync($"{AppsPage}/verify", jar.Header, Ct));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (sent.StatusCode, refused.StatusCode));
        Assert.Equal(LeveeErrors.SignInGuestRefused, await _handled.Task.WaitAsync(Ct));
        Assert.NotNull(_mergeAsked);
        Assert.False(DeletesCredential(refused));
        Assert.Equal(PendingTransfer, (await ReferenceAsync(jar.Header))?.Transfer);
    }

    [Fact]
    public async Task A_guests_move_still_to_be_answered_where_the_provider_sign_in_is_mapped_still_finishes_there_not_on_the_page()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = FirstPartyOnlyProvider(() => Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: GuestClaims);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var posted = await WhileTimePassesAsync(SendAsync(AppsPage, cookie, method: HttpMethod.Post));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, posted.StatusCode);
        Assert.Equal(0, _ran);
    }

    /// <summary>The sign-in carrying a guest that the browser's <paramref name="cookie"/> keeps, still to be answered.</summary>
    private async Task<MergeReference?> ReferenceAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        await sessions.LoadAsync(http);
        return await sessions.ReferenceAsync(http);
    }
}
