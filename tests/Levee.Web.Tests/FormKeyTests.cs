using System.Security.Claims;
using System.Text.RegularExpressions;
using Levee.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A form's idempotency key: written by HxForm, kept across its refusal, and the key its post fragment's write is sent
/// under for a signed-in visitor, so the form sent again after its answer was lost gets the first answer.
/// </summary>
public sealed partial class FormKeyTests : IAsyncDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _bodies = new();
    private readonly FakePlatform _platform;

    public FormKeyTests() => _platform = new(request =>
    {
        if (request.Headers.TryGetValues("Idempotency-Key", out var key))
        {
            _bodies[key.Single()] = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        return FakePlatform.Json("{}");
    });
    private WebApplication? _web;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private async Task<HttpClient> WebAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri("http://platform"))
            .ConfigurePrimaryHttpMessageHandler(() => _platform);
        _web = builder.Build();
        // The app's sign-in, standing in: the visitor the header names.
        _web.Use((http, next) =>
        {
            if (http.Request.Headers["X-Visitor"] is [{ } visitor])
            {
                http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", visitor)], "test"));
            }
            return next(http);
        });
        FragmentEndpoints.Map(_web, typeof(FormKeyTests).Assembly);
        await _web.StartAsync(Ct);
        return _web.GetTestClient();
    }

    private static HttpRequestMessage Post(string path, string? visitor, params (string Name, string Value)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))),
        };
        if (visitor is not null)
        {
            request.Headers.Add("X-Visitor", visitor);
        }
        return request;
    }

    private static List<string> Keys(string html) =>
        Regex.Matches(html, """<input type="hidden" name="idempotency-key" value="([^"]*)" />""").Select(m => m.Groups[1].Value).ToList();

    private List<string?> Sent() =>
        _platform.Sent.Select(r => r.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null).ToList();

    [Fact]
    public async Task A_signed_in_visitors_write_goes_under_its_forms_key_and_so_does_the_form_sent_again()
    {
        var web = await WebAsync();

        using var first = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("idempotency-key", "form-1")), Ct);
        using var again = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal((200, 200), ((int)first.StatusCode, (int)again.StatusCode));
        Assert.Equal(["form-1", "form-1"], Sent());
    }

    [Fact]
    public async Task An_anonymous_visitors_write_isnt_sent_under_its_forms_key()
    {
        var web = await WebAsync();

        using var posted = await web.SendAsync(Post("/acme/keyed", null, ("text", "Ship it"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal(200, (int)posted.StatusCode);
        Assert.NotEqual("form-1", Assert.Single(Sent()));
    }

    [Fact]
    public async Task A_second_write_of_one_operation_in_a_post_goes_under_the_key_numbered()
    {
        var web = await WebAsync();

        using var posted = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("times", "2"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal(200, (int)posted.StatusCode);
        Assert.Equal(["form-1", "form-1/2"], Sent());
    }

    [Fact]
    public async Task Writes_of_one_operation_started_together_take_their_numbered_keys_in_the_order_theyre_called()
    {
        var web = await WebAsync();

        using var posted = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("times", "3"), ("together", "true"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal(200, (int)posted.StatusCode);
        Assert.Contains(Keyed.Id(0).ToString(), _bodies["form-1"], StringComparison.Ordinal);
        Assert.Contains(Keyed.Id(1).ToString(), _bodies["form-1/2"], StringComparison.Ordinal);
        Assert.Contains(Keyed.Id(2).ToString(), _bodies["form-1/3"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("café")]
    [InlineData("no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-room-for-its-numbered-keys-no-ro")]
    public async Task A_posted_key_that_isnt_one_is_refused_nothing_sent_and_the_form_answered_with_a_fresh_one(string key)
    {
        var web = await WebAsync();

        using var posted = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("idempotency-key", key)), Ct);
        var html = await posted.Content.ReadAsStringAsync(Ct);

        Assert.Equal(422, (int)posted.StatusCode);
        Assert.Empty(_platform.Sent);
        Assert.True(Guid.TryParse(Assert.Single(Keys(html)), out _));
    }

    [Fact]
    public async Task A_form_posted_without_a_key_is_sent_under_the_clients_own()
    {
        var web = await WebAsync();

        using var posted = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it")), Ct);

        Assert.Equal(200, (int)posted.StatusCode);
        Assert.True(Guid.TryParse(Assert.Single(Sent()), out _));
    }

    [Fact]
    public async Task A_refused_form_keeps_its_key_and_one_answered_done_gets_a_fresh_one()
    {
        var web = await WebAsync();

        using var refused = await web.SendAsync(Post("/acme/keyed", "ada", ("text", ""), ("idempotency-key", "form-1")), Ct);
        using var done = await web.SendAsync(Post("/acme/keyed", "ada", ("text", "Ship it"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Equal(["form-1"], Keys(await refused.Content.ReadAsStringAsync(Ct)));
        var fresh = Assert.Single(Keys(await done.Content.ReadAsStringAsync(Ct)));
        Assert.NotEqual("form-1", fresh);
        Assert.True(Guid.TryParse(fresh, out _));
    }

    [Fact]
    public async Task A_refused_form_rendered_again_in_its_answer_keeps_its_key()
    {
        var web = await WebAsync();

        using var refused = await web.SendAsync(Post("/acme/keyed", "ada", ("text", ""), ("twice", "true"), ("idempotency-key", "form-1")), Ct);

        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Equal(["form-1"], Keys(await refused.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task A_form_refused_by_a_component_that_sends_nothing_keeps_its_key_too()
    {
        var web = await WebAsync();

        using var refused = await web.SendAsync(Post("/acme/plain", "ada", ("idempotency-key", "form-1")), Ct);

        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Equal(["form-1"], Keys(await refused.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task Of_two_forms_posting_to_one_place_in_a_refused_answer_only_the_first_keeps_the_key()
    {
        var web = await WebAsync();

        using var refused = await web.SendAsync(Post("/acme/keyed", "ada", ("text", ""), ("forms", "2"), ("idempotency-key", "form-1")), Ct);

        var keys = Keys(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, keys.Count);
        Assert.Equal("form-1", keys[0]);
        Assert.NotEqual("form-1", keys[1]);
    }

    [Fact]
    public async Task A_form_for_another_place_in_a_refused_answer_gets_a_fresh_key()
    {
        var web = await WebAsync();

        using var refused = await web.SendAsync(Post("/acme/keyed", "ada", ("text", ""), ("elsewhere", "globex"), ("idempotency-key", "form-1")), Ct);

        var keys = Keys(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, keys.Count);
        Assert.Equal("form-1", keys[0]);
        Assert.NotEqual("form-1", keys[1]);
        Assert.Contains("""action="/globex/keyed">""", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fragment("/{tenant}/keyed", Method = FragmentMethod.Post)]
    private sealed class Keyed : Fragment<Unit>
    {
        [Inject] private LeveeClient Platform { get; set; } = null!;

        [Parameter] public string Tenant { get; set; } = "";

        [Parameter] public string? Text { get; set; }

        [Parameter] public int Times { get; set; } = 1;

        [Parameter] public int Forms { get; set; } = 1;

        [Parameter] public string? Elsewhere { get; set; }

        [Parameter] public bool Together { get; set; }

        [Parameter] public bool Twice { get; set; }

        public static Guid Id(int i) => new($"00000000-0000-0000-0000-{i:D12}");

        protected override async Task<Result<Unit>> LoadAsync(CancellationToken ct)
        {
            if (string.IsNullOrEmpty(Text))
            {
                return Refuse("text", "Write something first.");
            }
            if (Together)
            {
                var all = await Task.WhenAll(Enumerable.Range(0, Times).Select(i => Platform.SendAsync(new ArchiveNote(Tenant, Id(i)), ct)));
                return all.FirstOrDefault(r => !r.IsSuccess, Unit.Value);
            }
            Result<Unit> sent = Unit.Value;
            for (var i = 0; i < Times && sent.IsSuccess; i++)
            {
                sent = await Platform.SendAsync(new ArchiveNote(Tenant, Guid.Empty), ct);
            }
            return sent;
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (Twice)
            {
                builder.OpenComponent<RendersTwice>(2);
                builder.AddComponentParameter(3, nameof(RendersTwice.Tenant), Tenant);
                builder.CloseComponent();
                return;
            }
            for (var i = 0; i < Forms; i++)
            {
                Form(builder, Tenant);
            }
            if (Elsewhere is not null)
            {
                Form(builder, Elsewhere);
            }
        }

        public static void Form(RenderTreeBuilder builder, string tenant)
        {
            builder.OpenComponent<HxForm>(0);
            builder.AddComponentParameter(1, nameof(HxForm.Post), FragmentUrl.FromRoute(typeof(Keyed), "/{tenant}/keyed", FragmentMethod.Post, tenant));
            builder.CloseComponent();
        }
    }

    /// <summary>A form whose parent renders twice: once as it starts, again after its own await.</summary>
    private sealed class RendersTwice : ComponentBase
    {
        [Parameter] public string Tenant { get; set; } = "";

        private int _renders;

        protected override async Task OnInitializedAsync()
        {
            await Task.Yield();
            _renders++;
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.AddMarkupContent(0, $"<p>{_renders}</p>");
            Keyed.Form(builder, Tenant);
        }
    }

    [Fragment("/{tenant}/plain", Method = FragmentMethod.Post)]
    private sealed class Plain : ComponentBase
    {
        [CascadingParameter] private HttpContext Http { get; set; } = null!;

        [Parameter] public string Tenant { get; set; } = "";

        protected override void OnInitialized() => Http.Refuse("text", "Write something first.");

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<HxForm>(0);
            builder.AddComponentParameter(1, nameof(HxForm.Post), FragmentUrl.FromRoute(typeof(Plain), "/{tenant}/plain", FragmentMethod.Post, Tenant));
            builder.CloseComponent();
        }
    }
}
