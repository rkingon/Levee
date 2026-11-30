using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Web.Tests;

/// <summary>A fragment's URL as the build makes it, and the components that wire htmx to one: what each writes, and refuses.</summary>
public sealed class FragmentTests
{
    private static readonly FragmentUrl List = FragmentUrl.FromRoute("/{tenant}/notes/list", FragmentMethod.Get, "acme");
    private static readonly FragmentUrl Save = FragmentUrl.FromRoute("/{tenant}/notes", FragmentMethod.Post, "acme");

    [Fact]
    public void A_url_fills_its_route_in_order_each_value_escaped_and_as_its_parameter_reads_it_back()
    {
        var url = FragmentUrl.FromRoute("/{team}/days/{day}/{id:guid}/{n}", FragmentMethod.Get,
            "a b/c", new DateOnly(2026, 11, 29), Guid.Parse("5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10"), 1.5m);

        Assert.Equal("/a%20b%2Fc/days/2026-11-29/5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10/1.5", url.Path);
        Assert.Equal(url.Path, url.ToString());
        Assert.Equal(FragmentMethod.Get, url.Method);
        Assert.Equal("/", FragmentUrl.FromRoute("/", FragmentMethod.Get).Path);
    }

    [Fact]
    public void A_url_is_refused_an_empty_value_or_a_count_its_route_doesnt_have()
    {
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute("/{team}/list", FragmentMethod.Get, ""));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute("/{team}/list", FragmentMethod.Get, [null]));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute("/{team}/list", FragmentMethod.Get));
        Assert.Throws<ArgumentException>(() => FragmentUrl.FromRoute("/{team}/list", FragmentMethod.Get, "a", "b"));
    }

    [Fact]
    public async Task A_region_fetches_into_itself_on_load_morphing_its_children_so_it_keeps_its_trigger()
    {
        var html = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["class"] = "flex" });

        Assert.Equal("""<div class="flex" hx-get="/acme/notes/list" hx-trigger="load" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region></div>""", html);
    }

    [Fact]
    public async Task A_live_region_fetches_again_on_its_event_and_trusts_the_content_the_page_gave_it()
    {
        var live = new SseEvent("notes");
        RenderFragment content = b => b.AddMarkupContent(0, "<ul></ul>");

        var empty = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Live"] = live });
        var painted = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["Live"] = live, ["ChildContent"] = content });
        var placeholder = await RenderAsync<HxRegion>(new() { ["Get"] = List, ["ChildContent"] = content });

        Assert.Contains("""hx-trigger="load, sse:notes" """, empty, StringComparison.Ordinal);
        Assert.Contains("""hx-trigger="sse:notes" """, painted, StringComparison.Ordinal);
        Assert.EndsWith("><ul></ul></div>", painted, StringComparison.Ordinal);
        // Without an event to follow, what it shows first is only until the fragment comes.
        Assert.Contains("""hx-trigger="load" """, placeholder, StringComparison.Ordinal);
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

        Assert.Equal("""<form id="note-form" hx-post="/acme/notes" hx-target="this" hx-swap="outerHTML" method="post" action="/acme/notes"></form>""", html);
    }

    [Fact]
    public async Task A_button_posts_its_one_thing_and_morphs_the_region_its_in_once_its_confirmed()
    {
        var html = await RenderAsync<HxButton>(new() { ["Post"] = Save, ["Confirm"] = "Sure?" });

        Assert.Equal("""<button type="button" hx-post="/acme/notes" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph" hx-confirm="Sure?"></button>""", html);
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

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters) where TComponent : IComponent
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }
}
