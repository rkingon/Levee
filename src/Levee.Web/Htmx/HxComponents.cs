using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.Web;

/// <summary>
/// An element that fetches a fragment into itself: on load, and again on its live page's event when <see cref="Live"/> says
/// one. It morphs what comes into its children (<c>morph:innerHTML</c>), so it stays the element that fetches, its trigger
/// with it; what the client owns inside survives the morph. Its content (<see cref="ChildContent"/>) is the first paint: a
/// placeholder until the fragment arrives or, on a live region, what the page already has, fetched again only on the event.
/// </summary>
public sealed class HxRegion : ComponentBase
{
    /// <summary>The attribute that marks a region, which an <see cref="HxButton"/> inside it targets.</summary>
    internal const string Marker = "data-levee-region";

    /// <summary>The fragment it shows: <c>Get="@NoteList.For(Tenant)"</c>.</summary>
    [Parameter, EditorRequired] public FragmentUrl Get { get; set; }

    /// <summary>The live page's event it fetches itself again on; the page's stream is its <c>sse-connect</c> ancestor's.</summary>
    [Parameter] public SseEvent? Live { get; set; }

    /// <summary>What it shows first.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The element's other attributes (<c>class</c>, <c>id</c>); never htmx's, which are the region's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var url = Hx.Url(Get, FragmentMethod.Get, nameof(HxRegion), nameof(Get));
        // A live region's content is what the page has now; any other's is a placeholder, so it asks once it's shown.
        var trigger = Live is { } live
            ? ChildContent is null ? $"load, sse:{live.Name}" : $"sse:{live.Name}"
            : "load";
        builder.OpenElement(0, "div");
        builder.AddMultipleAttributes(1, Hx.Passed(AdditionalAttributes, nameof(HxRegion), extends: true));
        builder.AddAttribute(2, "hx-get", url);
        builder.AddAttribute(3, "hx-trigger", trigger);
        builder.AddAttribute(4, "hx-swap", "morph:innerHTML");
        builder.AddAttribute(5, "hx-ext", Hx.Extensions(AdditionalAttributes, "morph"));
        builder.AddAttribute(6, Marker, true);
        builder.AddContent(7, ChildContent);
        builder.CloseElement();
    }
}

/// <summary>
/// A form that posts to a fragment and is answered in its own place: the answer replaces it (<c>outerHTML</c>), a refusal
/// (422, the form again, each error by its field, <c>aria-invalid="true"</c>) as a success is, and focus goes to the first
/// field the new form marks invalid.
/// </summary>
public sealed class HxForm : ComponentBase
{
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
        var url = Hx.Url(Post, FragmentMethod.Post, nameof(HxForm), nameof(Post));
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
        builder.AddContent(7, ChildContent);
        builder.CloseElement();
    }
}

/// <summary>
/// A button that sends one thing (its fragment's route says what) and morphs the <see cref="HxRegion"/> it's in with the
/// answer, which is that region's content as it is after it: an archive, a vote, a retry.
/// </summary>
public sealed class HxButton : ComponentBase
{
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
        var url = Hx.Url(Post, FragmentMethod.Post, nameof(HxButton), nameof(Post));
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

/// <summary>What the components share: the URL they take, checked, and attributes passed through that leave htmx's alone.</summary>
internal static class Hx
{
    /// <summary>What a component writes itself, and LEVEE035 refuses written by hand.</summary>
    private static readonly HashSet<string> Owned = new(StringComparer.OrdinalIgnoreCase)
    {
        "hx-get", "hx-post", "hx-put", "hx-patch", "hx-delete", "hx-target", "hx-trigger", "hx-select", "hx-swap",
    };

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
