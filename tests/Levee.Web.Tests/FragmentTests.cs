using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Web.Tests;

/// <summary>A fragment's URL as the build makes it, and the components that wire htmx to one: what each writes, and refuses.</summary>
public sealed class FragmentTests
{
    private static readonly FragmentUrl List = FragmentUrl.FromRoute(typeof(Probe), "/{tenant}/notes/list", FragmentMethod.Get, "acme");
    private static readonly FragmentUrl Save = FragmentUrl.FromRoute(typeof(Probe), "/{tenant}/notes", FragmentMethod.Post, "acme");

    [Fact]
    public void A_url_fills_its_route_in_order_each_value_escaped_and_as_its_parameter_reads_it_back()
    {
        var url = FragmentUrl.FromRoute(typeof(Probe), "/{team}/days/{day}/{id:guid}/{n}", FragmentMethod.Get,
            "a b/c", new DateOnly(2026, 11, 29), Guid.Parse("5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10"), 1.5m);

        Assert.Equal("/a%20b%2Fc/days/2026-11-29/5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10/1.5", url.Path);
        Assert.Equal(url.Path, url.ToString());
        Assert.Equal(FragmentMethod.Get, url.Method);
        Assert.Equal("/", FragmentUrl.FromRoute(typeof(Probe), "/", FragmentMethod.Get).Path);
    }

    [Fact]
    public void A_url_is_refused_an_empty_value_or_a_count_its_route_doesnt_have()
    {
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute(typeof(Probe), "/{team}/list", FragmentMethod.Get, ""));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute(typeof(Probe), "/{team}/list", FragmentMethod.Get, [null]));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute(typeof(Probe), "/{team}/list", FragmentMethod.Get));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute(typeof(Probe), "/{team}/list", FragmentMethod.Get, "a", "b"));
    }

    [Fact]
    public async Task A_region_fetches_into_itself_on_load_morphing_its_children_so_it_keeps_its_trigger()
    {
        var html = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["class"] = "flex" });

        Assert.Equal("""<div class="flex" hx-get="/acme/notes/list" hx-trigger="load, levee:refresh consume" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region></div>""", html);
    }

    [Fact]
    public async Task A_live_region_fetches_again_on_its_event_and_trusts_the_content_the_page_gave_it()
    {
        var live = new SseEvent("notes");
        RenderFragment content = b => b.AddMarkupContent(0, "<ul></ul>");

        var empty = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Live"] = live });
        var painted = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Live"] = live, ["ChildContent"] = content });
        var placeholder = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["ChildContent"] = content });

        Assert.Contains("""hx-trigger="load, sse:notes, levee:refresh consume" """, empty, StringComparison.Ordinal);
        Assert.Contains("""hx-trigger="sse:notes, levee:refresh consume" """, painted, StringComparison.Ordinal);
        Assert.EndsWith("><ul></ul></div>", painted, StringComparison.Ordinal);
        // Without an event to follow, what it shows first is only until the fragment comes.
        Assert.Contains("""hx-trigger="load, levee:refresh consume" """, placeholder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pushed_region_swaps_what_its_stream_pushes_and_fetches_only_when_it_has_no_content()
    {
        var notes = new SseEvent("notes");
        RenderFragment content = b => b.AddMarkupContent(0, "<ul></ul>");

        var painted = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Push"] = notes, ["ChildContent"] = content });
        var empty = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Push"] = notes });

        // No hx-get without a trigger: htmx would fetch a div on a click. Nor a refresh, which could land after a newer push.
        Assert.Equal("""<div sse-swap="notes" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region><ul></ul></div>""", painted);
        Assert.Equal("""<div hx-get="/acme/notes/list" hx-trigger="load" sse-swap="notes" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region></div>""", empty);
    }

    [Fact]
    public async Task A_rendered_region_paints_its_fragment_with_the_values_its_url_was_given_and_fetches_only_when_its_refreshed()
    {
        var id = Guid.Parse("5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10");
        var url = FragmentUrl.FromRoute(typeof(Shown), "/{TENANT}/notes/{id:guid}", FragmentMethod.Get, "acme", id);

        var html = await RenderAsync<HxRegion>(new() { ["Get"] = url, ["Rendered"] = true, ["class"] = "flex" });

        // Its one trigger is Levee's event, so a click inside fetches nothing; a button inside targets it by its marker and morphs it.
        Assert.Equal($"""<div class="flex" hx-get="{url}" hx-trigger="levee:refresh consume" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region><p>acme {id}</p></div>""", html);
    }

    [Fact]
    public async Task A_rendered_live_region_follows_its_stream_as_one_whose_content_is_its_fragment()
    {
        var url = FragmentUrl.FromRoute(typeof(Shown), "/{tenant}/notes/{id:guid}", FragmentMethod.Get, "acme", Guid.Empty);

        var live = await RenderAsync<HxRegion>(new() { ["Get"] = url, ["Rendered"] = true, ["Live"] = new SseEvent("notes") });
        var pushed = await RenderAsync<HxRegion>(new() { ["Get"] = url, ["Rendered"] = true, ["Push"] = new SseEvent("notes") });

        Assert.Equal($"""<div hx-get="{url}" hx-trigger="sse:notes, levee:refresh consume" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region><p>acme {Guid.Empty}</p></div>""", live);
        Assert.Equal($"""<div sse-swap="notes" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region><p>acme {Guid.Empty}</p></div>""", pushed);
    }

    [Fact]
    public async Task A_rendered_region_given_content_it_would_never_show_is_refused()
    {
        RenderFragment content = b => b.AddMarkupContent(0, "<p>Loading</p>");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RenderAsync<HxRegion>(new() { ["Get"] = List, ["Rendered"] = true, ["ChildContent"] = content }));
        var posted = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxRegion>(new() { ["Get"] = Save, ["Rendered"] = true }));

        Assert.StartsWith("<HxRegion> showing /acme/notes/list is given Rendered and content: its first paint is its fragment", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: give it no content, <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\" Rendered=\"true\" />", refused.Message, StringComparison.Ordinal);
        Assert.StartsWith("<HxRegion> fetches /acme/notes, a fragment marked Method = FragmentMethod.Post", posted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_region_follows_its_stream_one_way()
    {
        var both = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RenderAsync<HxRegion>(new() { ["Get"] = List, ["Push"] = new SseEvent("notes"), ["Live"] = new SseEvent("notes") }));

        Assert.StartsWith("<HxRegion> is given Push and Live", both.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_live_page_opens_its_one_stream_where_its_regions_and_feeds_follow_it()
    {
        RenderFragment content = b => b.AddMarkupContent(0, "<p>Hi</p>");

        var live = await RenderAsync<HxLive>(new() { ["Stream"] = "/acme/notes/live", ["class"] = "contents" });
        var feed = await RenderAsync<HxFeed>(new() { ["Html"] = new SseEvent("reply"), ["role"] = "log", ["ChildContent"] = content });

        Assert.Equal("""<div class="contents" hx-ext="sse" sse-connect="/acme/notes/live"></div>""", live);
        Assert.Equal("""<div role="log" sse-swap="reply" hx-swap="beforeend"><p>Hi</p></div>""", feed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxLive>(new() { ["Stream"] = "https://elsewhere/live" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxLive>(new() { ["Stream"] = "/live", ["sse-connect"] = "/other" }));
    }

    [Fact]
    public void A_url_keeps_its_fragment_and_its_route_values_for_a_stream_to_render_it()
    {
        var id = Guid.NewGuid();

        var url = FragmentUrl.FromRoute(typeof(Probe), "/{tenant}/notes/{id:guid}", FragmentMethod.Get, "acme", id);

        Assert.Equal(typeof(Probe), url.Component);
        Assert.Equal([new("tenant", (object?)"acme"), new("id", id)], url.Values);
    }

    [Fact]
    public async Task A_region_adds_the_extensions_it_is_given_to_its_own()
    {
        var html = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["hx-ext"] = "sse" });

        Assert.Contains("""hx-ext="morph, sse" """, html, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "hx-ext="));
    }

    [Fact]
    public async Task A_form_posts_to_its_fragment_and_targets_itself_whole()
    {
        var html = await RenderAsync<HxForm>(new() { ["Post"] = Save, ["id"] = "note-form" });
        var again = await RenderAsync<HxForm>(new() { ["Post"] = Save, ["id"] = "note-form" });

        var key = System.Text.RegularExpressions.Regex.Match(html, """<input type="hidden" name="idempotency-key" value="([0-9a-f-]{36})" />""").Groups[1].Value;
        Assert.Equal($"""<form id="note-form" hx-post="/acme/notes" hx-target="this" hx-swap="outerHTML" method="post" action="/acme/notes"><input type="hidden" name="idempotency-key" value="{key}" /></form>""", html);
        // A form shown again is a new request: its key is its own.
        Assert.DoesNotContain(key, again, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guest_key_inside_a_form_writes_no_second_key_the_forms_own_serving()
    {
        RenderFragment guestKey = builder =>
        {
            builder.OpenComponent<GuestKey>(0);
            builder.CloseComponent();
        };

        var html = await RenderAsync<HxForm>(new() { ["Post"] = Save, ["ChildContent"] = guestKey });

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "name=\"idempotency-key\""));
    }

    [Fact]
    public async Task A_button_posts_its_one_thing_and_morphs_the_region_its_in_once_its_confirmed()
    {
        var html = await RenderAsync<HxButton>(new() { ["Post"] = Save, ["Confirm"] = "Sure?" });

        Assert.Equal("""<button type="button" hx-post="/acme/notes" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph" hx-confirm="Sure?"></button>""", html);
    }

    [Fact]
    public async Task A_link_boosts_its_page_under_the_mount_and_leaves_the_window_where_it_was()
    {
        RenderFragment text = builder => builder.AddContent(0, "Billing");

        var html = await RenderAsync<HxLink>(new() { ["Href"] = "/orders?tab=billing#top", ["class"] = "tab", ["ChildContent"] = text });
        var mounted = await RenderAsync<HxLink>(new() { ["Href"] = "/orders?tab=billing" }, "/app");
        var escaped = await RenderAsync<HxLink>(new() { ["Href"] = "/customers/Acme%20Co" });
        var swap = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxLink>(new() { ["Href"] = "/orders", ["hx-swap"] = "outerHTML" }));

        Assert.Equal("""<a class="tab" href="/orders?tab=billing#top" hx-boost="true" hx-swap="innerHTML show:none" data-levee-keeps-place="">Billing</a>""", html);
        Assert.Contains("href=\"/app/orders?tab=billing\"", mounted, StringComparison.Ordinal);
        Assert.Contains("href=\"/customers/Acme%20Co\"", escaped, StringComparison.Ordinal);
        Assert.Contains("<HxLink> is given hx-swap, which it writes itself", swap.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?tab=billing")]
    [InlineData("orders")]
    [InlineData("//evil.example/orders")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/")]
    [InlineData("/app/../other")]
    [InlineData("/%2e%2e/other")]
    [InlineData("/%252e%252e/other")]
    [InlineData("/\t/evil.example")]
    [InlineData("/orders\n")]
    [InlineData("/app/.. /other")]
    [InlineData("/app/%2e%2e%20/other")]
    [InlineData("/app/a%2f..%2fother")]
    [InlineData("/app/a%5c..")]
    public async Task A_link_refuses_anything_but_a_page_of_the_webs_from_its_root(string href)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxLink>(new() { ["Href"] = href }));

        Assert.Contains("which isn't a page of the web's: Fix: write the page's path from the web's root", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("hx-swap")]
    [InlineData("hx-target")]
    [InlineData("data-hx-trigger")]
    public async Task A_component_given_htmx_it_writes_itself_refuses_it(string attribute)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxRegion>(new() { ["Get"] = List, [attribute] = "outerHTML" }));

        Assert.Contains($"<HxRegion> is given {attribute}, which it writes itself", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_region_refuses_a_post_and_a_form_a_get_or_no_url_at_all()
    {
        var region = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxRegion>(new() { ["Get"] = Save }));
        var form = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxForm>(new() { ["Post"] = List }));
        var unset = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync<HxButton>(new() { ["Post"] = default(FragmentUrl) }));

        Assert.StartsWith("<HxRegion> fetches /acme/notes, a fragment marked Method = FragmentMethod.Post", region.Message, StringComparison.Ordinal);
        Assert.StartsWith("<HxForm> posts to /acme/notes/list, a fragment marked Method = FragmentMethod.Get", form.Message, StringComparison.Ordinal);
        Assert.StartsWith("<HxButton>'s Post is unset", unset.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("notes.changed")]
    [InlineData("levee:closed")]
    public void An_event_is_named_as_a_trigger_can_name_it(string name) => Assert.Equal(name, new SseEvent(name).Name);

    [Theory]
    [InlineData("")]
    [InlineData("notes changed")]
    [InlineData("notes,changed")]
    [InlineData("1notes")]
    public void An_event_a_trigger_cant_name_is_refused(string name) => Assert.Throws<ArgumentException>(() => new SseEvent(name));

    [Fact]
    public async Task OrFail_is_the_value_and_a_failure_ends_the_render_with_its_error()
    {
        var error = Error.NotFound("notes.not_found", "No such note.");

        Assert.Equal(3, await Task.FromResult(Result<int>.Success(3)).OrFail());
        var failed = Assert.ThrowsAny<Exception>(() => Result<int>.Failure(error).OrFail());
        Assert.Same(error, Assert.IsType<FragmentFailedException>(failed).Error);
    }

    [Fact]
    public void A_form_refused_by_a_validation_failure_is_answered_422_with_each_error_by_its_field()
    {
        var http = Http.Context(htmx: true);

        var refused = http.Refuse(Error.Validation(LeveeErrors.InvalidInput, "The note is too long.",
            new Dictionary<string, IReadOnlyList<string>> { ["Text"] = ["At most 500 characters.", "No tabs."] }));

        Assert.Equal(422, http.Response.StatusCode);
        Assert.Equal("At most 500 characters. No tabs.", refused.For("text"));
        Assert.Null(refused.For("title"));
        Assert.Equal("The note is too long.", refused.Message);
        Assert.Equal(["Text"], refused.Fields);
    }

    [Fact]
    public void A_field_the_platform_couldnt_read_is_named_by_its_path_and_matched_as_the_field()
    {
        var http = Http.Context(htmx: true);

        var refused = http.Refuse(Error.InvalidInput(new System.Text.Json.JsonException("Not a number.", "$.priority", null, null), "notes.create"));

        Assert.Equal("Not a number.", refused.For("priority"));
        Assert.Null(refused.For("$"));
        Assert.Equal(["$.priority"], refused.Fields);
    }

    [Fact]
    public void A_field_the_web_refuses_itself_is_the_same_refusal()
    {
        var http = Http.Context(htmx: true);

        var refused = http.Refuse("text", "Write something first.");

        Assert.Equal(422, http.Response.StatusCode);
        Assert.Equal("Write something first.", refused.For("text"));
    }

    [Fact]
    public void A_failure_that_isnt_a_validation_fails_the_render_rather_than_refuse_the_form()
    {
        var http = Http.Context(htmx: true);
        var forbidden = Error.Forbidden("notes.hidden", "Not yours.");

        var failed = Assert.Throws<FragmentFailedException>(() => http.Refuse(forbidden));

        Assert.Same(forbidden, failed.Error);
        Assert.Equal(200, http.Response.StatusCode);
    }

    [Fact]
    public async Task Under_a_mount_every_url_a_component_writes_is_beneath_it_and_a_writes_refresh_names_the_same()
    {
        var region = await RenderAsync<HxRegion>(new() { ["Get"] = List }, "/app");
        var form = await RenderAsync<HxForm>(new() { ["Post"] = Save }, "/app");
        var button = await RenderAsync<HxButton>(new() { ["Post"] = Save }, "/app");
        var live = await RenderAsync<HxLive>(new() { ["Stream"] = "/acme/notes/live" }, "/app");
        var answered = Http.Context(htmx: true);
        answered.Request.PathBase = "/app";
        answered.Response.RefreshRegion(List);
        await Http.StartAsync(answered);

        Assert.Contains("hx-get=\"/app/acme/notes/list\"", region, StringComparison.Ordinal);
        Assert.Contains("hx-post=\"/app/acme/notes\"", form, StringComparison.Ordinal);
        Assert.Contains("action=\"/app/acme/notes\"", form, StringComparison.Ordinal);
        Assert.Contains("hx-post=\"/app/acme/notes\"", button, StringComparison.Ordinal);
        Assert.Contains("sse-connect=\"/app/acme/notes/live\"", live, StringComparison.Ordinal);
        Assert.Contains("\"/app/acme/notes/list\"", answered.Response.Headers["HX-Trigger"].ToString(), StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters, string? mount = null) where TComponent : IComponent
    {
        await using var services = new ServiceCollection().AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(new Microsoft.AspNetCore.Http.HttpContextAccessor
        {
            HttpContext = mount is null ? null : new Microsoft.AspNetCore.Http.DefaultHttpContext { Request = { PathBase = mount } },
        }).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }
}

/// <summary>A fragment a rendered region paints: the values it was given.</summary>
public sealed class Shown : ComponentBase
{
    [Parameter] public string Tenant { get; set; } = "";

    [Parameter] public Guid Id { get; set; }

    protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) =>
        builder.AddMarkupContent(0, $"<p>{Tenant} {Id}</p>");
}

/// <summary>A component a URL can name, for a URL made here as the build makes one.</summary>
public sealed class Probe : ComponentBase
{
    [Parameter] public string Tenant { get; set; } = "";
}
