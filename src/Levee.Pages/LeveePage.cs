using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// A page of the app's that Levee answers with: <c>@inherits LeveePage&lt;SignOutState&gt;</c>, in the app's own layout,
/// saying what <see cref="State"/> holds.
/// </summary>
public abstract class LeveePage<TState> : ComponentBase where TState : class
{
    /// <summary>What the page says, and where its forms and links go.</summary>
    [Parameter, EditorRequired] public TState State { get; set; } = null!;
}

/// <summary>
/// Where one of Levee's forms posts, with what it carries (its antiforgery token, the fields its handler reads back):
/// <see cref="PostForm"/> renders it.
/// </summary>
public sealed class PostTarget
{
    internal PostTarget(string action, IReadOnlyList<KeyValuePair<string, string>> hidden, IReadOnlyList<KeyValuePair<string, string>>? attributes = null) =>
        (Action, Hidden, Attributes) = (action, hidden, attributes ?? []);

    internal string Action { get; }

    internal IReadOnlyList<KeyValuePair<string, string>> Hidden { get; }

    /// <summary>The form element's own attributes a script of Levee's reads (a passkey's ceremony), beside method and action.</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> Attributes { get; }

    /// <summary>A form to <paramref name="path"/> under the web's path base, carrying the browser's antiforgery token and <paramref name="returnUrl"/>.</summary>
    internal static PostTarget To(HttpContext http, string path, string returnUrl) =>
        Form(http, $"{http.Request.PathBase}{path}", [new("returnUrl", returnUrl)]);

    /// <summary>
    /// A form to <paramref name="action"/>, already the address the browser posts to (its mount included), carrying the
    /// browser's antiforgery token, under the field name the app configured, and exactly <paramref name="fields"/>.
    /// </summary>
    internal static PostTarget Form(HttpContext http, string action, IEnumerable<KeyValuePair<string, string>> fields,
        IReadOnlyList<KeyValuePair<string, string>>? attributes = null)
    {
        var tokens = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        return new(action, [new(tokens.FormFieldName, tokens.RequestToken!), .. fields], attributes);
    }
}

/// <summary>
/// A form posting to one of Levee's (<see cref="To"/>): its action and what it carries are Levee's, everything inside it and
/// its other attributes the app's. <c>&lt;PostForm To="@State.SignOut" class="..."&gt;&lt;button&gt;Sign out&lt;/button&gt;&lt;/PostForm&gt;</c>.
/// </summary>
public sealed class PostForm : ComponentBase
{
    /// <summary>Where it posts, as a page's state gives it.</summary>
    [Parameter, EditorRequired] public PostTarget To { get; set; } = null!;

    /// <summary>The form's own content: its fields and its button.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The element's other attributes (<c>class</c>); never its method, its action or one Levee's script reads, which are Levee's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(To);
        builder.OpenElement(0, "form");
        builder.AddMultipleAttributes(1, AdditionalAttributes?.Where(a => !a.Key.Equals("method", StringComparison.OrdinalIgnoreCase)
            && !a.Key.Equals("action", StringComparison.OrdinalIgnoreCase) && !To.Attributes.Any(l => l.Key.Equals(a.Key, StringComparison.OrdinalIgnoreCase))));
        builder.AddAttribute(2, "method", "post");
        builder.AddAttribute(3, "action", To.Action);
        foreach (var (name, value) in To.Attributes)
        {
            builder.AddAttribute(4, name, value);
        }
        foreach (var (name, value) in To.Hidden)
        {
            builder.OpenElement(5, "input");
            builder.AddAttribute(6, "type", "hidden");
            builder.AddAttribute(7, "name", name);
            builder.AddAttribute(8, "value", value);
            builder.CloseElement();
        }
        builder.AddContent(9, ChildContent);
        builder.CloseElement();
    }
}

/// <summary>Renders a page of the app's as the whole response.</summary>
internal static class LeveePages
{
    /// <summary>
    /// The browser's antiforgery cookie kept as it was where this request didn't carry it: a response with no form of its own
    /// (a navigation from another site, which never carries the Strict cookie) never replaces it, whatever minted one before.
    /// </summary>
    public static void KeepAntiforgeryCookie(HttpContext http)
    {
        if (http.RequestServices.GetService<IOptions<AntiforgeryOptions>>()?.Value.Cookie.Name is { } name && !http.Request.Cookies.ContainsKey(name))
        {
            http.Response.OnStarting(() =>
            {
                var kept = http.Response.Headers.SetCookie.Where(c => c is null || !c.StartsWith(name + "=", StringComparison.Ordinal)).ToArray();
                http.Response.Headers.SetCookie = kept;
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>
    /// <paramref name="page"/> rendered with <paramref name="state"/>, the whole response, never kept by a cache. A page of links
    /// alone keeps the browser's antiforgery cookie as it was: one this request didn't carry (a callback from another site never
    /// carries the Strict cookie) is never replaced by a token the app's layout asks for, since it's who the browser is to its guest.
    /// </summary>
    public static Task RenderAsync(HttpContext http, Type? page, object state, int status, bool linksAlone = false)
    {
        // Named as each mapping starts; a web that never mapped one has no page of it to render.
        ArgumentNullException.ThrowIfNull(page);
        http.Response.Headers.CacheControl = "no-store";
        if (linksAlone)
        {
            KeepAntiforgeryCookie(http);
        }
        return new RazorComponentResult(page, new Dictionary<string, object?>(StringComparer.Ordinal) { [nameof(LeveePage<object>.State)] = state })
        {
            StatusCode = status,
            PreventStreamingRendering = true,
        }.ExecuteAsync(http);
    }
}
