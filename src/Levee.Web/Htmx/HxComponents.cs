using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>
/// An element that shows a fragment (<see cref="Get"/>) and morphs what comes for it into its children
/// (<c>morph:innerHTML</c>), so it stays the element that fetches and follows, and the one an <see cref="HxButton"/> inside
/// answers into; what the client owns inside survives the morph. What it shows first is one of three. A placeholder, its
/// content (<see cref="ChildContent"/>), until the fragment it fetches once it's shown arrives. On a live region, what the
/// page already has, its content: the HTML its page's stream pushes for <see cref="Push"/> replaces it, sent again as the
/// stream opens only when what it loaded changed since, and a region following the signal <see cref="Live"/> names fetches
/// itself again on it, once as the stream follows and on each change. Or the fragment itself (<see cref="Rendered"/>),
/// rendered with the page, which it never fetches again as it's shown. With none, it fetches its fragment once it's shown,
/// but for a pushed region, which its stream fills as it opens. Any but a pushed one fetches itself again on purpose, on
/// Levee's <c>levee:refresh</c>: fired on it or inside it (<c>htmx.trigger(this, 'levee:refresh')</c>), or by a write's
/// answer (<c>Http.Response.RefreshRegion(NoteActivity.For(Tenant))</c>); a click inside never fetches it.
/// </summary>
public sealed class HxRegion : ComponentBase
{
    /// <summary>The attribute that marks a region, which an <see cref="HxButton"/> inside it targets.</summary>
    internal const string Marker = "data-levee-region";

    /// <summary>
    /// Levee's event a region fetches itself again on, and the nearest one only (<c>consume</c>): fired on it or anything
    /// inside it (<c>htmx.trigger(element, 'levee:refresh')</c>), or by a write's answer
    /// (<see cref="HtmxResponseExtensions.RefreshRegion"/>).
    /// </summary>
    internal const string Refresh = "levee:refresh consume";

    /// <summary>The fragment it shows: <c>Get="@NoteList.For(Tenant)"</c>.</summary>
    [Parameter, EditorRequired] public FragmentUrl Get { get; set; }

    /// <summary>
    /// The live page's event whose HTML it morphs in, the fragment rendered by the stream as it changes
    /// (<c>LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))</c>); the stream is its <see cref="HxLive"/>'s.
    /// </summary>
    [Parameter] public SseEvent? Push { get; set; }

    /// <summary>
    /// The live page's event it fetches itself again on (<c>LiveEvent.Changed(NoteEvents.Changed)</c>), where the stream
    /// can't render its fragment as it is; the stream is its <see cref="HxLive"/>'s.
    /// </summary>
    [Parameter] public SseEvent? Live { get; set; }

    /// <summary>
    /// Whether its first paint is its fragment, rendered with the page: <see cref="Get"/>'s component, given the values its
    /// <c>For</c> was given, loading as the page's caller inside the page's request (its failure is the page's), so it's
    /// given no content. A plain region then fetches itself only when it's refreshed (<c>levee:refresh</c>); with
    /// <see cref="Push"/> or <see cref="Live"/>, it's that live region's first paint.
    /// </summary>
    [Parameter] public bool Rendered { get; set; }

    /// <summary>What it shows first: a placeholder, or on a live region what the page already has.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The element's other attributes (<c>class</c>, <c>id</c>); never htmx's, which are the region's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    /// <summary>The first paint of the <see cref="HxLive"/> it's in, told what its content loaded.</summary>
    [CascadingParameter] private FirstPaint? Page { get; set; }

    [CascadingParameter] private HttpContext? Http { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    private FragmentLoad? _load;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var url = Hx.Mounted(Http, Services, Hx.Url(Get, FragmentMethod.Get, nameof(HxRegion), nameof(Get)));
        if (Push is not null && Live is not null)
        {
            throw new InvalidOperationException("<HxRegion> is given Push and Live: it follows its stream one way, the HTML the stream pushes (Push) or a signal it fetches again on (Live).");
        }
        if (Rendered && ChildContent is not null)
        {
            throw new InvalidOperationException(WebChecks.RegionRenderedWithContent.Format(url));
        }
        var content = Rendered ? FragmentRenderer.Component(Get) : ChildContent;
        // A live region's content is what the page has now, as a rendered fragment is on any region; other content is a
        // placeholder, so it asks once it's shown. A pushed one in a live page doesn't: what it would fetch could be older
        // than the stream's opening, which pushes it once it follows; nor is it refreshed, as what it fetched could land
        // after a newer push.
        var trigger = (Live, Push, content) switch
        {
            ({ } live, _, null) => $"load, sse:{live.Name}, {Refresh}",
            ({ } live, _, _) => $"sse:{live.Name}, {Refresh}",
            (null, { }, { }) => null,
            (null, { }, null) when Page is not null => null,
            (null, { }, null) => "load",
            (null, null, _) when Rendered => Refresh,
            _ => $"load, {Refresh}",
        };
        if (Push is { } shown && content is not null && Page is { } page)
        {
            _load ??= new FragmentLoad(Get.Component, digest => page.Showed(shown, digest));
        }
        builder.OpenElement(0, "div");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxRegion), extends: true));
        // No hx-get without a trigger: htmx would fetch a div on a click, which bubbles from every button inside.
        if (trigger is not null)
        {
            builder.AddAttribute(2, "hx-get", url);
            builder.AddAttribute(3, "hx-trigger", trigger);
        }
        if (Push is { } push)
        {
            builder.AddAttribute(4, "sse-swap", push.Name);
        }
        builder.AddAttribute(5, "hx-swap", "morph:innerHTML");
        builder.AddAttribute(6, "hx-ext", Hx.Extensions(AdditionalAttributes, "morph"));
        builder.AddAttribute(7, Marker, true);
        if (_load is not null)
        {
            builder.OpenComponent<CascadingValue<FragmentLoad>>(8);
            builder.AddComponentParameter(9, nameof(CascadingValue<FragmentLoad>.Value), _load);
            builder.AddComponentParameter(10, nameof(CascadingValue<FragmentLoad>.IsFixed), true);
            builder.AddComponentParameter(11, nameof(CascadingValue<FragmentLoad>.ChildContent), content);
            builder.CloseComponent();
        }
        else
        {
            builder.AddContent(12, content);
        }
        builder.CloseElement();
    }
}

/// <summary>
/// A live page's one stream: the element whose <c>sse-connect</c> opens <see cref="Stream"/>, the endpoint answering
/// <c>LeveeClient.Live(...)</c>, which every <see cref="HxRegion"/> and <see cref="HxFeed"/> inside it follows. Its URL
/// carries what each pushed region's first paint loaded, so the stream sends it again as it opens only if it changed since.
/// </summary>
public sealed class HxLive : ComponentBase
{
    /// <summary>The stream's path, the page's own route's values in it: <c>Stream="@($"/{Tenant}/notes/live")"</c>.</summary>
    [Parameter, EditorRequired] public string Stream { get; set; } = "";

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The element's other attributes (<c>class</c>, <c>id</c>); never htmx's, which are the stream's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    /// <summary>The page's request, whose caller the stream is held to.</summary>
    [CascadingParameter] private Microsoft.AspNetCore.Http.HttpContext? Request { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    private FirstPaint? _page;

    // A region's fragment loads after this renders, so the URL is written again once it has.
    protected override void OnInitialized() => _page = new FirstPaint(() => _ = InvokeAsync(StateHasChanged));

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!Stream.StartsWith('/') || Stream.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"<HxLive>'s Stream is '{Stream}': give it the path of the web's own stream endpoint, Stream=\"@($\"/{{Tenant}}/notes/live\")\".");
        }
        builder.OpenElement(0, "div");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxLive), extends: true));
        builder.AddAttribute(2, "hx-ext", Hx.Extensions(AdditionalAttributes, "sse"));
        builder.AddAttribute(3, "sse-connect", _page!.Url(Hx.Mounted(Request, Services, Stream), LiveCaller.Of(Request?.User)));
        builder.OpenComponent<CascadingValue<FirstPaint>>(4);
        builder.AddComponentParameter(5, nameof(CascadingValue<FirstPaint>.Value), _page);
        builder.AddComponentParameter(6, nameof(CascadingValue<FirstPaint>.IsFixed), true);
        builder.AddComponentParameter(7, nameof(CascadingValue<FirstPaint>.ChildContent), ChildContent);
        builder.CloseComponent();
        builder.CloseElement();
    }
}

/// <summary>
/// An element that HTML made as its live page's stream goes (a reply as it's written, <c>LiveEvent.Html</c>) is added to the
/// end of (<c>beforeend</c>), each event's as it comes. Its content is what the page has so far.
/// </summary>
public sealed class HxFeed : ComponentBase
{
    /// <summary>The live page's event whose HTML it adds: <c>Html="@ReplyEvents.Written"</c>.</summary>
    [Parameter, EditorRequired] public SseEvent Html { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The element's other attributes (<c>class</c>, <c>id</c>, <c>role="log"</c>); never htmx's, which are the feed's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (Html.Name is null)
        {
            throw new InvalidOperationException("<HxFeed>'s Html is unset: give it the stream's event, Html=\"@ReplyEvents.Written\".");
        }
        builder.OpenElement(0, "div");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxFeed), extends: false));
        builder.AddAttribute(2, "sse-swap", Html.Name);
        builder.AddAttribute(3, "hx-swap", "beforeend");
        builder.AddContent(4, ChildContent);
        builder.CloseElement();
    }
}

/// <summary>
/// A form that posts to a fragment and is answered in its own place: the answer replaces it (<c>outerHTML</c>), a refusal
/// (422, the form again, each error by its field, <c>aria-invalid="true"</c>) as a success is, and focus goes to the first
/// field the new form marks invalid. It carries an idempotency key, fresh as it's shown and kept across its refusal, which
/// its post fragment's write is sent under by whoever is signed in as it's sent: sent again after its answer was lost, it gets the first.
/// </summary>
public sealed class HxForm : ComponentBase
{
    [CascadingParameter] private HttpContext? Http { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    // Named, so no app's own cascading parameter takes it.
    internal const string Cascaded = "Levee.HxForm";

    // Once per form: rendered again (a parent rendering twice), it keeps the key it took, the one its refusal kept included.
    private string? _key;

    /// <summary>The fragment it posts to, marked <c>[Fragment(..., Method = FragmentMethod.Post)]</c>: <c>Post="@SaveNote.For(Tenant)"</c>.</summary>
    [Parameter, EditorRequired] public FragmentUrl Post { get; set; }

    /// <summary>
    /// The event that sends it, when it isn't its submit: one an element inside fires (<c>htmx.trigger(form, 'sorted')</c> on a drop).
    /// </summary>
    [Parameter] public string? On { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The form's other attributes (<c>class</c>, <c>id</c>); never htmx's, which are the form's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var url = Hx.Mounted(Http, Services, Hx.Url(Post, FragmentMethod.Post, nameof(HxForm), nameof(Post)));
        builder.OpenElement(0, "form");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxForm), extends: false));
        builder.AddAttribute(2, "hx-post", url);
        builder.AddAttribute(3, "hx-target", "this");
        builder.AddAttribute(4, "hx-swap", "outerHTML");
        if (On is not null)
        {
            builder.AddAttribute(8, "hx-trigger", new SseEvent(On).Name);
        }
        // Static rendering gives a form without one the page's own URL, which no fragment is.
        builder.AddAttribute(5, "method", "post");
        builder.AddAttribute(6, "action", url);
        builder.OpenElement(7, "input");
        builder.AddAttribute(9, "type", "hidden");
        builder.AddAttribute(10, "name", PostedKey.Field);
        builder.AddAttribute(11, "value", _key ??= PostedKey.For(Http, Post));
        builder.CloseElement();
        // A <GuestKey /> inside reads it and writes no second key: two make the post's key none.
        builder.OpenComponent<CascadingValue<HxForm>>(12);
        builder.AddComponentParameter(13, nameof(CascadingValue<HxForm>.Name), Cascaded);
        builder.AddComponentParameter(14, nameof(CascadingValue<HxForm>.Value), this);
        builder.AddComponentParameter(15, nameof(CascadingValue<HxForm>.IsFixed), true);
        builder.AddComponentParameter(16, nameof(CascadingValue<HxForm>.ChildContent), ChildContent);
        builder.CloseComponent();
        builder.CloseElement();
    }
}

/// <summary>
/// The key a form that starts a guest (<c>SignInAsGuestAsync</c>) carries, fresh as the page renders: the guest is made under
/// it, so the form sent again after its answer was lost is answered with the same guest, not a second one. Inside a plain
/// form, beside <c>&lt;AntiforgeryToken /&gt;</c>; inside an <see cref="HxForm"/> it writes nothing, the form's own key serving.
/// </summary>
public sealed class GuestKey : ComponentBase
{
    [CascadingParameter(Name = HxForm.Cascaded)] private HxForm? Form { get; set; }

    /// <summary>The field it posts: an endpoint reads the form's key from it, to send the guest's first write under the same key.</summary>
    public const string Field = PostedKey.Field;

    // Once per form: rendered again, it keeps the key it took.
    private string? _key;

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (Form is not null)
        {
            return;
        }
        builder.OpenElement(0, "input");
        builder.AddAttribute(1, "type", "hidden");
        builder.AddAttribute(2, "name", Field);
        // Stamped with when it was rendered, on the web's clock: a guest start reads a page rendered after the browser's guest was
        // presented as a browser that lost it.
        builder.AddAttribute(3, "value", _key ??= Guid.CreateVersion7((Services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow()).ToString());
        builder.CloseElement();
    }
}

/// <summary>
/// A button that sends one thing (its fragment's route says what) and morphs the <see cref="HxRegion"/> it's in with the
/// answer, which is that region's content as it is after it: an archive, a vote, a retry.
/// </summary>
public sealed class HxButton : ComponentBase
{
    [CascadingParameter] private HttpContext? Http { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    /// <summary>The fragment it posts to, marked <c>[Fragment(..., Method = FragmentMethod.Post)]</c>: <c>Post="@ArchiveNote.For(Tenant, note.Id)"</c>.</summary>
    [Parameter, EditorRequired] public FragmentUrl Post { get; set; }

    /// <summary>A question the browser asks first (<c>hx-confirm</c>); sent only when it's answered yes.</summary>
    [Parameter] public string? Confirm { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The button's other attributes (<c>class</c>, <c>disabled</c>); never htmx's, which are the button's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var url = Hx.Mounted(Http, Services, Hx.Url(Post, FragmentMethod.Post, nameof(HxButton), nameof(Post)));
        builder.OpenElement(0, "button");
        builder.AddAttribute(1, "type", "button");
        builder.AddMultipleAttributes(2, Hx.Passed(AdditionalAttributes, nameof(HxButton), extends: true));
        builder.AddAttribute(3, "hx-post", url);
        builder.AddAttribute(4, "hx-target", $"closest [{HxRegion.Marker}]");
        builder.AddAttribute(5, "hx-swap", "morph:innerHTML");
        builder.AddAttribute(6, "hx-ext", Hx.Extensions(AdditionalAttributes, "morph"));
        if (Confirm is { Length: > 0 } confirm)
        {
            builder.AddAttribute(7, "hx-confirm", confirm);
        }
        builder.AddContent(8, ChildContent);
        builder.CloseElement();
    }
}

/// <summary>
/// A link to a page of the web's that keeps the reader's place: a tab (<c>/orders?tab=billing</c>) whose page the server renders
/// whole, swapped in as a boosted navigation (its address pushed, its title taken) with the window left where it was, never
/// scrolled to the top. Without script it's a plain link; back and forward load the page as they always do.
/// </summary>
public sealed class HxLink : ComponentBase
{
    [CascadingParameter] private HttpContext? Http { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    /// <summary>The page's path and query in the web, written from its root as its route is (<c>/orders?tab=billing</c>); the mount is added.</summary>
    [Parameter, EditorRequired] public string Href { get; set; } = "";

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The link's other attributes (<c>class</c>, <c>aria-current</c>); never htmx's, which are the link's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var href = Hx.Mounted(Http, Services, Page(Href));
        builder.OpenElement(0, "a");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxLink), extends: false)
            .Where(a => !string.Equals(a.Key, "hx-boost", StringComparison.OrdinalIgnoreCase)));
        builder.AddAttribute(2, "href", href);
        builder.AddAttribute(3, "hx-boost", "true");
        // Boosted, htmx swaps the body and scrolls to its top; show:none keeps the window where the reader left it.
        builder.AddAttribute(4, "hx-swap", "innerHTML show:none");
        // The runtime shows the last one clicked, and holds the window's height until the page's regions have fetched, so a
        // shorter page never clamps it.
        builder.AddAttribute(5, "data-levee-keeps-place", "");
        builder.AddContent(6, ChildContent);
        builder.CloseElement();
    }

    /// <summary>
    /// A page of the web's own, from its root, as the browser reads it: a boosted navigation is only ever the web asking itself.
    /// A tab or a newline the browser drops, a backslash it reads as a slash, and a dot segment, spelled or escaped, are none.
    /// </summary>
    private static string Page(string href)
    {
        var end = href.IndexOfAny(['?', '#']);
        var path = end < 0 ? href : href[..end];
        if (!ReturnAddress.IsLocal(href) || path.Contains('\\', StringComparison.Ordinal) || path.Split('/').Any(DotSegment))
        {
            throw new InvalidOperationException($"<HxLink>'s Href is {(href.Length == 0 ? "unset" : href)}, which isn't a page of the web's: "
                + "Fix: write the page's path from the web's root, as its route is, Href=\"/orders?tab=billing\"; the web's mount is added.");
        }
        return href;
    }

    /// <summary>A segment the browser reads as a dot segment or a separator once it's decoded (twice) and trimmed, as it trims one.</summary>
    private static bool DotSegment(string segment)
    {
        var decoded = Uri.UnescapeDataString(Uri.UnescapeDataString(segment));
        return decoded.Trim() is "." or ".." || decoded.IndexOfAny(['/', '\\']) >= 0;
    }
}

/// <summary>What the components share: the URL they take, checked, and attributes passed through that leave htmx's alone.</summary>
internal static class Hx
{
    /// <summary>What a component writes itself, and LEVEE035 refuses written by hand.</summary>
    private static readonly HashSet<string> Owned = new(StringComparer.OrdinalIgnoreCase)
    {
        "hx-get", "hx-post", "hx-put", "hx-patch", "hx-delete", "hx-target", "hx-trigger", "hx-select", "hx-swap", "sse-connect", "sse-swap",
    };

    /// <summary>
    /// <paramref name="path"/>, a route of the web's own, under the web's mount (its request's path base): the page's request,
    /// or, rendered outside one (a live page's stream), the request the render runs in.
    /// </summary>
    public static string Mounted(HttpContext? http, IServiceProvider services, string path)
    {
        var request = http ?? (services.GetService(typeof(IHttpContextAccessor)) as IHttpContextAccessor)?.HttpContext;
        return request is { Request.PathBase: { HasValue: true } mount } ? mount + path : path;
    }

    public static string Url(FragmentUrl url, FragmentMethod method, string component, string parameter)
    {
        if (url.Path is null)
        {
            throw new InvalidOperationException($"<{component}>'s {parameter} is unset: give it the fragment's URL, {parameter}=\"@NoteList.For(Tenant)\".");
        }
        if (url.Method != method)
        {
            throw new InvalidOperationException($"<{component}> {(method == FragmentMethod.Get ? "fetches" : "posts to")} {url.Path}, a fragment marked "
                + $"Method = FragmentMethod.{url.Method}: a region fetches a Get fragment, a form or a button posts to a Post one.");
        }
        return url.Path;
    }

    /// <summary>The attributes a component was given, refused when they're htmx's own.</summary>
    /// <param name="extends">Whether the component writes hx-ext itself (<see cref="Extensions"/>), so the one given is merged there.</param>
    public static IEnumerable<KeyValuePair<string, object>> Passed(IReadOnlyDictionary<string, object>? attributes, string component, bool extends)
    {
        if (attributes is null)
        {
            return [];
        }
        foreach (var name in attributes.Keys)
        {
            if (Owned.Contains(name.StartsWith("data-", StringComparison.OrdinalIgnoreCase) ? name[5..] : name))
            {
                throw new InvalidOperationException($"<{component}> is given {name}, which it writes itself: its fragment's URL says what it asks for, and it targets and swaps as it's made to.");
            }
        }
        return attributes.Where(a => !extends || !string.Equals(a.Key, "hx-ext", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The extensions an element names besides the one it needs: <c>hx-ext</c> adds up.</summary>
    public static string Extensions(IReadOnlyDictionary<string, object>? attributes, string needed)
    {
        var given = attributes?.FirstOrDefault(a => string.Equals(a.Key, "hx-ext", StringComparison.OrdinalIgnoreCase)).Value?.ToString();
        var names = (given ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(n => n != needed);
        return string.Join(", ", names.Prepend(needed));
    }
}
