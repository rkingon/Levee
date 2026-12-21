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
        using var expired = await SendAsync("/app/sign-in/continue?state=spent", cookie: null);

        Assert.Equal(HttpStatusCode.NotFound, signIn.StatusCode);
        Assert.Equal("/app/again?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", ended.Headers.Location!.OriginalString);
        Assert.Equal((HttpStatusCode.OK, "no one back to /app/anyone?tab=2"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        // A guest is still the provider's to make, with no page.
        Assert.StartsWith("https://identity.test/connect/authorize", guest.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains($"{LeveeSignIn.GuestParameter}=1", guest.Headers.Location!.Query, StringComparison.Ordinal);
        // A same-site step past its minute starts again where the web signs in: its own page.
        Assert.Equal("/app/again", expired.Headers.Location!.OriginalString);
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
