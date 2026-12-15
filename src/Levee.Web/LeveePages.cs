using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// The pages a person reads that Levee.Web answers with, each the app's own component, rendered in its own layout: Levee
/// gives it what to say (<see cref="LeveePage{TState}.State"/>), where its form posts and the form's antiforgery token. Each is
/// named where the web composes (<c>AddLeveeWeb(o => o.Pages.SignOut&lt;SignOut&gt;())</c>), and the call that maps what
/// answers with it refuses to start without it.
/// </summary>
public sealed class LeveeWebPages
{
    internal LeveeWebPages()
    {
    }

    internal Type? SignOutPage { get; private set; }

    internal Type? SignInFailedPage { get; private set; }

    internal Type? SessionUnavailablePage { get; private set; }

    internal Type? DevelopmentSignInPage { get; private set; }

    /// <summary>The page whose form signs the browser out, at <see cref="LeveeWebPaths.SignOut"/>: a link elsewhere reaches it, never the sign-out itself.</summary>
    public void SignOut<TPage>() where TPage : LeveePage<SignOutState> => SignOutPage = typeof(TPage);

    /// <summary>The page a sign-in that didn't finish answers with (400 refused, 502 the provider failing): its ways to go on.</summary>
    public void SignInFailed<TPage>() where TPage : LeveePage<SignInFailedState> => SignInFailedPage = typeof(TPage);

    /// <summary>The page a request whose session couldn't be checked just now answers with, 503: its ways to go on.</summary>
    public void SessionUnavailable<TPage>() where TPage : LeveePage<SessionUnavailableState> => SessionUnavailablePage = typeof(TPage);

    /// <summary>Development's sign-in form, at <see cref="LeveeWebPaths.SignIn"/>: who you are, by the fields the app names, no password.</summary>
    public void DevelopmentSignIn<TPage>() where TPage : LeveePage<DevelopmentSignInState> => DevelopmentSignInPage = typeof(TPage);

    internal static LeveeWebPages Of(IServiceProvider services) => services.GetRequiredService<IOptions<LeveeWebOptions>>().Value.Pages;

    /// <summary>Each page <paramref name="mapping"/> answers with, refused as it starts unless the app named its own.</summary>
    internal static void Require(IServiceProvider services, string mapping, params (string Name, Func<LeveeWebPages, Type?> Page, string State)[] pages)
    {
        var named = Of(services);
        if (pages.FirstOrDefault(p => p.Page(named) is null) is { Name: { } missing } page)
        {
            throw new InvalidOperationException(WebChecks.PageMissing.Format(mapping, missing, page.State));
        }
    }

    /// <summary>
    /// <paramref name="page"/> rendered with <paramref name="state"/>, the whole response, never kept by a cache. A page of links
    /// alone keeps the browser's antiforgery cookie as it was: one this request didn't carry (a callback from another site never
    /// carries the Strict cookie) is never replaced by a token the app's layout asks for, since it's who the browser is to its guest.
    /// </summary>
    internal static Task RenderAsync(HttpContext http, Type? page, object state, int status, bool linksAlone = false)
    {
        // Named as each mapping starts; a web that never mapped one has no page of it to render.
        ArgumentNullException.ThrowIfNull(page);
        http.Response.Headers.CacheControl = "no-store";
        if (linksAlone && http.RequestServices.GetService<IOptions<AntiforgeryOptions>>()?.Value.Cookie.Name is { } name && !http.Request.Cookies.ContainsKey(name))
        {
            http.Response.OnStarting(() =>
            {
                var kept = http.Response.Headers.SetCookie.Where(c => c is null || !c.StartsWith(name + "=", StringComparison.Ordinal)).ToArray();
                http.Response.Headers.SetCookie = kept;
                return Task.CompletedTask;
            });
        }
        return new RazorComponentResult(page, new Dictionary<string, object?>(StringComparer.Ordinal) { [nameof(LeveePage<object>.State)] = state })
        {
            StatusCode = status,
            PreventStreamingRendering = true,
        }.ExecuteAsync(http);
    }
}

/// <summary>A page of the app's as an endpoint's result.</summary>
internal sealed class PageResult(Type? page, object state, int status) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext) => LeveeWebPages.RenderAsync(httpContext, page, state, status);
}

/// <summary>
/// A page of the app's that Levee.Web answers with: <c>@inherits LeveePage&lt;SignOutState&gt;</c>, in the app's own layout,
/// saying what <see cref="State"/> holds.
/// </summary>
public abstract class LeveePage<TState> : ComponentBase where TState : class
{
    /// <summary>What the page says, and where its forms and links go.</summary>
    [Parameter, EditorRequired] public TState State { get; set; } = null!;
}

/// <summary>
/// The sign-out's page: a form that signs the browser out, whoever is signed in and any sign-in still to finish; or, where
/// the browser was carried here from another site and its one same-site step didn't hold, a link to take it.
/// </summary>
public sealed class SignOutState
{
    internal SignOutState(PostTarget? signOut, string? @continue) => (SignOut, Continue) = (signOut, @continue);

    /// <summary>
    /// The form that signs out, <c>&lt;PostForm To="@State.SignOut"&gt;&lt;button&gt;Sign out&lt;/button&gt;&lt;/PostForm&gt;</c>;
    /// null where <see cref="Continue"/> is the way on.
    /// </summary>
    public PostTarget? SignOut { get; }

    /// <summary>
    /// The sign-out's same-site step, for the person to take (a link, never followed by itself: a browser that keeps no cookie
    /// would follow it forever); null where <see cref="SignOut"/> is the form.
    /// </summary>
    public string? Continue { get; }
}

/// <summary>A sign-in that didn't finish, and the ways on from it.</summary>
public sealed class SignInFailedState
{
    internal SignInFailedState(bool refused, string? tryAgain, string? finishSignIn, string? signOut, string traceId) =>
        (Refused, TryAgain, FinishSignIn, SignOut, TraceId) = (refused, tryAgain, finishSignIn, signOut, traceId);

    /// <summary>Refused (the provider's answer, or a browser that came back without its state), 400; else the provider failed, 502.</summary>
    public bool Refused { get; }

    /// <summary>
    /// Where the sign-in starts again as it began (an app's own start from its page, a guest's as a guest's); null where the
    /// browser's work went to whoever signed in on it before, whose sign-in is <see cref="FinishSignIn"/>.
    /// </summary>
    public string? TryAgain { get; }

    /// <summary>
    /// Where the browser finishes the sign-in of the person who signed in on it before, whose answer never arrived and who now
    /// holds what was made here: until they sign in again, or the browser signs out (<see cref="SignOut"/>), any other sign-in
    /// is refused. Null otherwise.
    /// </summary>
    public string? FinishSignIn { get; }

    /// <summary>The sign-out's page, beside <see cref="FinishSignIn"/>; null otherwise.</summary>
    public string? SignOut { get; }

    /// <summary>The request's trace id, as the log has it.</summary>
    public string TraceId { get; }
}

/// <summary>A request whose session couldn't be checked just now, 503, nothing of it lost, and the ways on from it.</summary>
public sealed class SessionUnavailableState
{
    internal SessionUnavailableState(string? tryAgain, string? finishSignIn, string? signOut, string traceId) =>
        (TryAgain, FinishSignIn, SignOut, TraceId) = (tryAgain, finishSignIn, signOut, traceId);

    /// <summary>The page again, for a GET whose session may answer in a moment; null otherwise.</summary>
    public string? TryAgain { get; }

    /// <summary>
    /// Where a sign-in carrying the browser's guest, still to be answered, finishes, back to the page; null when there's none.
    /// </summary>
    public string? FinishSignIn { get; }

    /// <summary>The sign-out's page, beside <see cref="FinishSignIn"/>, to start again; null otherwise.</summary>
    public string? SignOut { get; }

    /// <summary>The request's trace id, as the log has it.</summary>
    public string TraceId { get; }
}

/// <summary>Development's sign-in: who you are, by the fields the app names, no password.</summary>
public sealed class DevelopmentSignInState
{
    internal DevelopmentSignInState(IReadOnlyList<DevelopmentSignInField> fields, IReadOnlyList<KeyValuePair<string, string>> signedInAs, string? error,
        PostTarget signIn, PostTarget? signOut) =>
        (Fields, SignedInAs, Error, SignIn, SignOut) = (fields, signedInAs, error, signIn, signOut);

    /// <summary>
    /// What to ask, in order, each an input named <see cref="DevelopmentSignInField.Name"/> inside <see cref="SignIn"/>'s form,
    /// holding <see cref="DevelopmentSignInField.Value"/> before anyone types.
    /// </summary>
    public IReadOnlyList<DevelopmentSignInField> Fields { get; }

    /// <summary>Who's signed in now: each field's label and the value the caller was signed in with, in order; empty for no one.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SignedInAs { get; }

    /// <summary>Why the form came back (none of the fields given), 422; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>The form that signs in.</summary>
    public PostTarget SignIn { get; }

    /// <summary>The form that signs out, for someone signed in; null for no one.</summary>
    public PostTarget? SignOut { get; }
}

/// <summary>Where one of Levee's forms posts, with what it carries (its antiforgery token, its return address): <see cref="PostForm"/> renders it.</summary>
public sealed class PostTarget
{
    internal PostTarget(string action, IReadOnlyList<KeyValuePair<string, string>> hidden) => (Action, Hidden) = (action, hidden);

    internal string Action { get; }

    internal IReadOnlyList<KeyValuePair<string, string>> Hidden { get; }

    /// <summary>A form to <paramref name="path"/> under the web's path base, carrying the browser's antiforgery token and <paramref name="returnUrl"/>.</summary>
    internal static PostTarget To(HttpContext http, string path, string returnUrl)
    {
        var tokens = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        return new($"{http.Request.PathBase}{path}", [new(tokens.FormFieldName, tokens.RequestToken!), new("returnUrl", returnUrl)]);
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

    /// <summary>The element's other attributes (<c>class</c>); never its method or action, which are Levee's.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(To);
        builder.OpenElement(0, "form");
        builder.AddMultipleAttributes(1, AdditionalAttributes?.Where(a => !a.Key.Equals("method", StringComparison.OrdinalIgnoreCase) && !a.Key.Equals("action", StringComparison.OrdinalIgnoreCase)));
        builder.AddAttribute(2, "method", "post");
        builder.AddAttribute(3, "action", To.Action);
        foreach (var (name, value) in To.Hidden)
        {
            builder.OpenElement(4, "input");
            builder.AddAttribute(5, "type", "hidden");
            builder.AddAttribute(6, "name", name);
            builder.AddAttribute(7, "value", value);
            builder.CloseElement();
        }
        builder.AddContent(8, ChildContent);
        builder.CloseElement();
    }
}
