using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// A first-party code's send from a browser whose guest its claim alone holds: the guest given back, as who the page posts
/// next, whatever the send answers; and a fragment's failure keeps what its response set for the browser but a minted antiforgery cookie.
/// </summary>
public sealed partial class SignInTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_code_send_that_gives_the_browser_its_held_guest_back_hands_the_page_that_guests_token_whatever_it_answers(bool sends, bool refreshUnanswered)
    {
        var refreshDown = false;
        var guests = Guests;
        _provider = form => refreshDown && form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"temporarily_unavailable"}""", System.Text.Encoding.UTF8, "application/json"),
            })
            : form.Contains("login_hint=", StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":5}""",
                        System.Text.Encoding.UTF8, "application/json"),
                })
                : guests(form);
        await WebAsync(
            oidc: o =>
            {
                if (sends)
                {
                    o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge";
                }
            },
            map: web =>
            {
                web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                {
                    var sent = await http.SendSignInCodeAsync("person@example.test", ct);
                    http.Response.Headers["X-Caller"] = http.User.FindFirst("sub")?.Value ?? "";
                    return sent is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok();
                });
                web.MapPost("/check", async (HttpContext http, IAntiforgery antiforgery) =>
                    Results.Text($"{http.User.FindFirst("sub")?.Value}:{await antiforgery.IsRequestValidAsync(http)}"));
            });
        // The guest's first form committed and its answer lost: the browser never had its cookie, and its claim names the guest.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
        }
        if (refreshUnanswered)
        {
            // The guest's access token past its time, and the provider not answering its refresh as the send gives it back.
            _time.Advance(TimeSpan.FromMinutes(20));
            refreshDown = true;
        }

        // Without a challenge endpoint the provider names, the send fails after the guest is back.
        using var sent = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);
        var refreshes = Asked.Count(a => a.Contains("grant_type=refresh_token", StringComparison.Ordinal));
        refreshDown = false;
        if (refreshUnanswered)
        {
            // An unanswered refresh is asked again a moment later.
            _time.Advance(TimeSpan.FromMinutes(1));
        }
        var jar = new Jar();
        jar.Apply(sent);
        var token = System.Text.Json.JsonDocument.Parse(Assert.Single(sent.Headers.GetValues("HX-Trigger"))).RootElement
            .GetProperty("levee:antiforgery").GetProperty("token").GetString()!;
        using var client = _web!.GetTestClient();
        using var next = new HttpRequestMessage(HttpMethod.Post, "https://web.test/check");
        next.Headers.Add("Cookie", Browsed(jar.Header).Header);
        next.Headers.Add("RequestVerificationToken", token);
        using var checkedNext = await client.SendAsync(next, Ct);

        Assert.Equal(sends ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, sent.StatusCode);
        Assert.NotNull(SessionCookie(sent));
        // The request is the guest only where its session held as it was given back.
        Assert.Equal((refreshUnanswered ? 1 : 0, refreshUnanswered ? "" : "g1"), (refreshes, Assert.Single(sent.Headers.GetValues("X-Caller"))));
        Assert.Equal("g1:True", await checkedNext.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_guest_form_sent_again_whose_guest_is_given_back_with_its_refresh_unanswered_hands_the_page_that_guests_token()
    {
        var refreshDown = false;
        var guests = Guests;
        _provider = form => refreshDown && form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"temporarily_unavailable"}""", System.Text.Encoding.UTF8, "application/json"),
            })
            : guests(form);
        await WebAsync(map: web => web.MapPost("/check", async (HttpContext http, IAntiforgery antiforgery) =>
            Results.Text($"{http.User.FindFirst("sub")?.Value}:{await antiforgery.IsRequestValidAsync(http)}")));
        var key = RenderedNow;
        // Its answer lost: the browser never had the guest's cookie, and sends the form again once the guest's token is past its time.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: key))
        {
        }
        _time.Advance(TimeSpan.FromMinutes(20));
        refreshDown = true;

        using var again = await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post, guestKey: key);
        refreshDown = false;
        _time.Advance(TimeSpan.FromMinutes(1));
        var jar = new Jar();
        jar.Apply(again);
        var token = System.Text.Json.JsonDocument.Parse(Assert.Single(again.Headers.GetValues("HX-Trigger"))).RootElement
            .GetProperty("levee:antiforgery").GetProperty("token").GetString()!;
        using var client = _web!.GetTestClient();
        using var next = new HttpRequestMessage(HttpMethod.Post, "https://web.test/check");
        next.Headers.Add("Cookie", Browsed(jar.Header).Header);
        next.Headers.Add("RequestVerificationToken", token);
        using var checkedNext = await client.SendAsync(next, Ct);

        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await again.Content.ReadAsStringAsync(Ct)));
        Assert.Equal("g1:True", await checkedNext.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_held_guest_whose_session_is_gone_for_good_is_not_given_back_and_the_page_keeps_the_visitors_token(bool keyed)
    {
        var refused = false;
        var guests = Guests;
        _provider = form => refused && form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"invalid_grant"}""", System.Text.Encoding.UTF8, "application/json"),
            })
            : form.Contains("login_hint=", StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":5}""",
                        System.Text.Encoding.UTF8, "application/json"),
                })
                : guests(form);
        await WebAsync(
            oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge",
            map: web =>
            {
                web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                {
                    var sent = await http.SendSignInCodeAsync("person@example.test", ct);
                    return sent is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok();
                });
                web.MapPost("/check", async (HttpContext http, IAntiforgery antiforgery) =>
                    Results.Text($"{http.User.FindFirst("sub")?.Value}:{await antiforgery.IsRequestValidAsync(http)}"));
            });
        var key = RenderedNow;
        // The guest's first form committed and its answer lost; then its token is past its time and the provider refuses its refresh.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: key))
        {
        }
        _time.Advance(TimeSpan.FromMinutes(20));
        refused = true;

        using var answered = keyed
            ? await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post, guestKey: key)
            : await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);
        var jar = new Jar();
        jar.Apply(answered);
        var (cookies, visitors) = Browsed(jar.Header);
        // The token the page posts next: one the answer handed it, else the one it had.
        var token = answered.Headers.TryGetValues("HX-Trigger", out var triggers) && System.Text.Json.JsonDocument.Parse(triggers.Single()).RootElement
            .TryGetProperty("levee:antiforgery", out var handed) ? handed.GetProperty("token").GetString()! : visitors!;
        using var client = _web!.GetTestClient();
        using var next = new HttpRequestMessage(HttpMethod.Post, "https://web.test/check");
        next.Headers.Add("Cookie", cookies);
        next.Headers.Add("RequestVerificationToken", token);
        using var checkedNext = await client.SendAsync(next, Ct);
        // Ended where it's kept as it was found gone: sent again, nothing gives it back (its refresh isn't asked again), and the
        // form sent again starts a guest of its own.
        using var again = keyed
            ? await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post, guestKey: key)
            : await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);

        Assert.Equal(1, Asked.Count(a => a.Contains("grant_type=refresh_token", StringComparison.Ordinal)));
        Assert.Equal(keyed ? 2 : 1, Asked.Count(a => a.Contains("grant_type=urn", StringComparison.Ordinal) && a.Contains("guest", StringComparison.Ordinal)));
        Assert.Equal((keyed ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, HttpStatusCode.OK), (answered.StatusCode, again.StatusCode));
        // Nothing written for the guest's credential, not even its deletion: another tab may hold its cookie.
        Assert.DoesNotContain(answered.Headers.TryGetValues("Set-Cookie", out var set) ? set : [], c => c.StartsWith(".Levee.Session", StringComparison.Ordinal));
        Assert.Equal(":True", await checkedNext.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_held_guest_given_back_after_another_credential_was_found_gone_is_judged_on_its_own()
    {
        _provider = Guests;
        await WebAsync();
        // The guest's first form committed and its answer lost: the browser never had its cookie, and its claim names the guest.
        string made;
        using (var first = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
            made = SessionCookie(first)!;
        }
        // A credential of this web's that nothing opens, found gone as the page loads: its sign-in begins, carrying the guest.
        var unopened = made[..made.IndexOf('=', StringComparison.Ordinal)][..^12] + "AAAAAAAAAAAA=not-a-credential";

        using var page = await SendAsync("/", Browser + "; " + unopened);
        var jar = new Jar();
        jar.Apply(page);

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains(made[..(made.IndexOf('=', StringComparison.Ordinal) + 1)], jar.Header, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_fragments_code_send_failing_after_it_gave_the_held_guest_back_keeps_its_cookie_and_the_guests_token()
    {
        await GuestFormWebAsync();
        var page = await FormPageAsync();
        using (await PostGuestFormAsync(page, Guid.CreateVersion7(_time.GetUtcNow()).ToString(), before: false))
        {
        }

        using var sent = await PostFragmentAsync("/code-send", page);

        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.NotNull(SessionCookie(sent));
        Assert.Contains("levee:antiforgery", Assert.Single(sent.Headers.GetValues("HX-Trigger")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_fragments_failure_keeps_the_cookies_its_response_set_but_an_antiforgery_cookie_it_minted()
    {
        await GuestFormWebAsync();
        var page = await FormPageAsync();

        using var failed = await PostFragmentAsync("/sets-cookies-and-fails", page);

        var set = failed.Headers.GetValues("Set-Cookie").Select(c => c.Split('=')[0]).ToList();
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Contains("kept", set);
        Assert.DoesNotContain(_web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name, set);
    }

    private async Task<HttpResponseMessage> PostFragmentAsync(string path, (string Token, string Cookie) page)
    {
        using var client = _web!.GetTestClient();
        using var post = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + path) { Content = new FormUrlEncodedContent([]) };
        post.Headers.Add("RequestVerificationToken", page.Token);
        post.Headers.Add("Cookie", page.Cookie);
        post.Headers.Add("HX-Request", "true");
        return await client.SendAsync(post, Ct);
    }

    [Fragment("/code-send", Method = FragmentMethod.Post)]
    private sealed class CodeSend : Fragment<SignInCodeSent>
    {
        protected override Task<Result<SignInCodeSent>> LoadAsync(CancellationToken ct) => Http.SendSignInCodeAsync("person@example.test", ct);

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, "<p>Sent.</p>");
    }

    [Fragment("/sets-cookies-and-fails", Method = FragmentMethod.Post)]
    private sealed class SetsCookiesAndFails : Fragment<Unit>
    {
        [Inject] private IOptions<AntiforgeryOptions> Antiforgery { get; set; } = null!;

        protected override Task<Result<Unit>> LoadAsync(CancellationToken ct)
        {
            Http.Response.Cookies.Append("kept", "1");
            Http.Response.Cookies.Append(Antiforgery.Value.Cookie.Name!, "minted");
            return Task.FromResult<Result<Unit>>(Error.Conflict("test.failed", "It failed."));
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, "<p>Never.</p>");
    }
}
