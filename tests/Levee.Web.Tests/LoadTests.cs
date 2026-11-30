using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Web.Tests;

/// <summary>
/// A component that shows what the platform answers loads it before it renders (<see cref="Fragment{TData}"/>): static
/// rendering renders a component that awaits in OnInitializedAsync once before the await ends, which a load that answers at
/// once never shows, so these load late.
/// </summary>
public sealed class LoadTests
{
    [Fact]
    public async Task The_old_shape_renders_before_its_await_ends_reading_what_it_hasnt_loaded()
    {
        // What a trial's scaffold did: passed against a stub that answered at once, 500 against a platform that didn't.
        var failed = await Assert.ThrowsAnyAsync<Exception>(() => RenderAsync<AwaitsInInitialized>());

        Assert.IsType<NullReferenceException>(failed);
    }

    [Fact]
    public async Task A_fragment_renders_once_with_what_its_load_answered_however_late()
    {
        Counted.Renders = 0;

        var html = await RenderAsync<Counted>();

        Assert.Equal("<p>3 notes</p>", html);
        Assert.Equal(1, Counted.Renders);
    }

    [Fact]
    public async Task A_load_that_fails_ends_the_render_as_OrFail_does()
    {
        var failed = await Assert.ThrowsAsync<FragmentFailedException>(() => RenderAsync<Fails>(new() { ["Kind"] = ErrorKind.Forbidden }));

        Assert.Equal("notes.hidden", failed.Error.Code);
    }

    [Fact]
    public async Task A_validation_failure_fails_a_get_and_refuses_a_posts_form_422()
    {
        var get = Http.Context(htmx: true);
        var post = Http.Context(htmx: true);

        await Assert.ThrowsAsync<FragmentFailedException>(() => RenderAsync<Fails>(new() { ["Kind"] = ErrorKind.Validation }, get));
        var html = await RenderAsync<Posts>(new() { ["Text"] = "" }, post);

        Assert.Equal(200, get.Response.StatusCode);
        Assert.Equal(422, post.Response.StatusCode);
        Assert.Equal("<p>refused: Write something first.</p>", html);
    }

    [Fact]
    public async Task A_post_that_isnt_refused_renders_what_it_sent()
    {
        var post = Http.Context(htmx: true);

        var html = await RenderAsync<Posts>(new() { ["Text"] = "Ship it" }, post);

        Assert.Equal(200, post.Response.StatusCode);
        Assert.Equal("<p>saved: Ship it</p>", html);
    }

    [Fact]
    public async Task A_parent_that_renders_twice_gets_one_load_and_no_render_before_it()
    {
        Counted.Loads = 0;
        Counted.Renders = 0;

        var html = await RenderAsync<RendersTwice>();

        Assert.Equal("<p>3 notes</p>", html);
        Assert.Equal(1, Counted.Loads);
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?>? parameters = null, HttpContext? http = null) where TComponent : IComponent
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            void Component(RenderTreeBuilder builder)
            {
                builder.OpenComponent<TComponent>(0);
                foreach (var (name, value) in parameters ?? [])
                {
                    builder.AddComponentParameter(1, name, value);
                }
                builder.CloseComponent();
            }
            var root = await renderer.RenderComponentAsync<CascadingValue<HttpContext?>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<HttpContext>.Value)] = http,
                [nameof(CascadingValue<HttpContext>.IsFixed)] = true,
                [nameof(CascadingValue<HttpContext>.ChildContent)] = (RenderFragment)Component,
            }));
            return root.ToHtmlString();
        });
    }

    private sealed record Notes(int Count);

    /// <summary>The trap: an await in OnInitializedAsync, its result read in the markup.</summary>
    private sealed class AwaitsInInitialized : ComponentBase
    {
        private Notes? _notes;

        protected override async Task OnInitializedAsync()
        {
            await Task.Delay(10);
            _notes = new Notes(3);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, $"<p>{_notes!.Count} notes</p>");
    }

    private sealed class Counted : Fragment<Notes>
    {
        public static int Renders;
        public static int Loads;

        [Parameter] public object? Changes { get; set; }

        protected override async Task<Result<Notes>> LoadAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref Loads);
            await Task.Delay(10, ct);
            return new Notes(3);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            Interlocked.Increment(ref Renders);
            builder.AddMarkupContent(0, $"<p>{Data.Count} notes</p>");
        }
    }

    private sealed class Fails : Fragment<Notes>
    {
        [Parameter] public ErrorKind Kind { get; set; }

        protected override async Task<Result<Notes>> LoadAsync(CancellationToken ct)
        {
            await Task.Yield();
            return Kind == ErrorKind.Validation ? Refuse("text", "Not text.") : Error.Forbidden("notes.hidden", "Not yours to see.");
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Data.Count);
    }

    [Fragment("/notes", Method = FragmentMethod.Post)]
    private sealed class Posts : Fragment<Notes>
    {
        [Parameter] public string Text { get; set; } = "";

        protected override async Task<Result<Notes>> LoadAsync(CancellationToken ct)
        {
            await Task.Yield();
            return Text.Length == 0 ? Refuse("text", "Write something first.") : new Notes(1);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddMarkupContent(0, Refused is { } refused ? $"<p>refused: {refused.For("text")}</p>" : $"<p>saved: {Text}</p>");
    }

    /// <summary>A parent whose own await renders it twice, its child's parameters set again before the child's load ends.</summary>
    private sealed class RendersTwice : ComponentBase
    {
        private object _changes = new();

        protected override async Task OnInitializedAsync()
        {
            await Task.Yield();
            _changes = new object();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<Counted>(0);
            // Not a primitive, so Blazor sets the child's parameters again on the second render.
            builder.AddComponentParameter(1, "Changes", _changes);
            builder.CloseComponent();
        }
    }
}
