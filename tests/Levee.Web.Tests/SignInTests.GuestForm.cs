using System.Net;
using Levee.Client;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A post fragment that starts its visitor's guest and then writes as it: the write goes under the form's key, so the form sent
/// again after its answer was lost is the same guest writing once, and a send before the guest, as no one, takes no key.
/// </summary>
public sealed partial class SignInTests
{
    private FakePlatform? _platform;

    /// <summary>A whole web (MapLeveeWeb) whose fragment starts a guest, in front of a platform that keeps what each write carried.</summary>
    private async Task GuestFormWebAsync()
    {
        _platform = new FakePlatform(_ => FakePlatform.Json("{}"));
        _provider = form => Task.FromResult(form.Contains("grant_type=urn", StringComparison.Ordinal) ? GuestAnswer() : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync(environment: "Development", services: s =>
        {
            s.AddAppSignIn();
            s.AddLeveeWeb(o => o.RunVite = false);
            s.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri("http://platform"))
                .AddHttpMessageHandler<ForwardSession>()
                .ConfigurePrimaryHttpMessageHandler(() => _platform);
            s.AddTransient<ForwardSession>().AddHttpContextAccessor();
        }, map: web =>
        {
            web.MapGet("/token", (HttpContext http, IAntiforgery antiforgery) => antiforgery.GetAndStoreTokens(http).RequestToken);
            web.MapLeveeWeb<AssetsApp>();
        });
    }

    /// <summary>The session's access token with each call, as a web's forwarding handler sends it; none for no one.</summary>
    private sealed class ForwardSession(IHttpContextAccessor accessor) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync("access_token") is { } token)
            {
                request.Headers.Authorization = new("Bearer", token);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The form posted as a browser with no session sends it: its antiforgery token and cookie, and its key.</summary>
    private async Task<HttpResponseMessage> PostGuestFormAsync((string Token, string Cookie) page, string key, bool before)
    {
        using var client = _web!.GetTestClient();
        using var post = new HttpRequestMessage(HttpMethod.Post, "https://web.test/guest-note")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("idempotency-key", key), KeyValuePair.Create("before", before ? "true" : "false")]),
        };
        post.Headers.Add("RequestVerificationToken", page.Token);
        post.Headers.Add("Cookie", page.Cookie);
        return await client.SendAsync(post, Ct);
    }

    private async Task<(string Token, string Cookie)> FormPageAsync()
    {
        using var client = _web!.GetTestClient();
        using var issued = await client.GetAsync("https://web.test/token", Ct);
        return (await issued.Content.ReadAsStringAsync(Ct), string.Join("; ", issued.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
    }

    private List<(string? Key, string? Bearer)> Writes() => _platform!.Sent
        .Select(r => (r.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null, r.Headers.Authorization?.Parameter))
        .ToList();

    [Fact]
    public async Task A_post_fragment_that_starts_its_guest_writes_under_its_forms_key_so_the_form_sent_again_writes_once()
    {
        await GuestFormWebAsync();
        var page = await FormPageAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        // Its answer lost: the browser keeps no cookie of it, and sends the form again as it was.
        using var first = await PostGuestFormAsync(page, key, before: false);
        using var again = await PostGuestFormAsync(page, key, before: false);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal([(key, "guest-access"), (key, "guest-access")], Writes());
    }

    [Fact]
    public async Task A_send_as_no_one_before_the_post_starts_its_guest_takes_no_key_and_leaves_the_forms_key_to_the_guests_write()
    {
        await GuestFormWebAsync();
        var page = await FormPageAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var posted = await PostGuestFormAsync(page, key, before: true);

        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.Equal([(null, null), (key, "guest-access")], Writes());
    }

    [Fragment("/guest-note", Method = FragmentMethod.Post)]
    private sealed class GuestNote : Fragment<Unit>
    {
        [Inject] private LeveeClient Platform { get; set; } = null!;

        [Parameter] public bool Before { get; set; }

        protected override async Task<Result<Unit>> LoadAsync(CancellationToken ct)
        {
            if (Before && await Platform.SendAsync(new ArchiveNote("acme", Guid.Empty), ct) is { IsSuccess: false } anonymous)
            {
                return anonymous;
            }
            if (await Http.SignInAsGuestAsync(ct) is { IsSuccess: false } refused)
            {
                return refused.Error!;
            }
            return await Platform.SendAsync(new ArchiveNote("acme", Guid.Empty), ct);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, "<p>Kept.</p>");
    }
}
