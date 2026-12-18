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
    [Fact]
    public async Task A_code_send_that_gives_the_browser_its_held_guest_back_hands_the_page_that_guests_token_whatever_it_answers()
    {
        _provider = Guests;
        await WebAsync(map: web => web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
            await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok()));
        // The guest's first form committed and its answer lost: the browser never had its cookie, and its claim names the guest.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
        }

        // The provider names no challenge endpoint: the send fails after the guest is back.
        using var sent = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);

        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.NotNull(SessionCookie(sent));
        Assert.Contains("levee:antiforgery", Assert.Single(sent.Headers.GetValues("HX-Trigger")), StringComparison.Ordinal);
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
