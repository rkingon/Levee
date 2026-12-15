using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Fixtures;

/// <summary>
/// A test web's sign-in, as an app names it: its paths, and its pages, each a component whose markup says what its state
/// holds, where a test reads it (its links by their words, the trace id, the form's action and fields).
/// </summary>
internal static class AppSignIn
{
    public const string SignIn = "/sign-in";
    public const string SignOut = "/sign-out";
    public const string Continue = "/sign-in/continue";
    public const string Guest = "/guest";
    public const string LiveRecheck = "/live/recheck";

    /// <summary>The paths and pages named, and what renders a page; a <paramref name="signIn"/> of the test's own in place of <see cref="SignIn"/>.</summary>
    public static IServiceCollection AddAppSignIn(this IServiceCollection services, string? signIn = null)
    {
        services.AddRazorComponents();
        return services.Configure<LeveeWebOptions>(o => Use(o, signIn));
    }

    /// <summary>The paths and pages, a <paramref name="signIn"/> of the test's own in place of <see cref="SignIn"/>.</summary>
    public static void Use(LeveeWebOptions o, string? signIn = null)
    {
        o.Paths.SignIn = signIn ?? SignIn;
        o.Paths.SignOut = SignOut;
        o.Paths.Continue = Continue;
        o.Paths.Guest = Guest;
        o.Paths.LiveRecheck = LiveRecheck;
        o.Pages.SignOut<SignOutPage>();
        o.Pages.SignInFailed<SignInFailedPage>();
        o.Pages.SessionUnavailable<SessionUnavailablePage>();
        o.Pages.DevelopmentSignIn<DevelopmentSignInPage>();
    }

    /// <summary>The test page of <paramref name="kind"/> (<c>SignOut</c>, <c>SignInFailed</c>, ...) alone, named.</summary>
    public static void Name(LeveeWebPages pages, string kind)
    {
        switch (kind)
        {
            case nameof(LeveeWebPages.SignOut): pages.SignOut<SignOutPage>(); break;
            case nameof(LeveeWebPages.SignInFailed): pages.SignInFailed<SignInFailedPage>(); break;
            case nameof(LeveeWebPages.SessionUnavailable): pages.SessionUnavailable<SessionUnavailablePage>(); break;
            case nameof(LeveeWebPages.DevelopmentSignIn): pages.DevelopmentSignIn<DevelopmentSignInPage>(); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private static string Link(string? href, string words) => href is null ? "" : $"""<p><a href="{WebUtility.HtmlEncode(href)}">{words}</a></p>""";

    private static void Page(RenderTreeBuilder builder, string title, string body, RenderFragment? form = null)
    {
        builder.AddMarkupContent(0, $"""<!DOCTYPE html><html lang="en"><head><title>{title}</title></head><body><h1>{title}</h1>{body}""");
        builder.AddContent(1, form);
        builder.AddMarkupContent(2, "</body></html>");
    }

    private static string Trace(string traceId) => $"<p><small>Trace id: <code>{WebUtility.HtmlEncode(traceId)}</code></small></p>";

    private sealed class SignOutPage : LeveePage<SignOutState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => Page(builder, "Sign out", Link(State.Continue, "Continue to sign out"),
            State.SignOut is null ? null : b =>
            {
                b.OpenComponent<PostForm>(0);
                b.AddComponentParameter(1, nameof(PostForm.To), State.SignOut);
                b.AddComponentParameter(2, nameof(PostForm.ChildContent), (RenderFragment)(c => c.AddMarkupContent(0, """<button type="submit">Sign out</button>""")));
                b.CloseComponent();
            });
    }

    private sealed class SignInFailedPage : LeveePage<SignInFailedState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => Page(builder, "Sign-in didn't finish",
            $"<p>{(State.Refused ? "Refused" : "The provider failed")}.</p>" + Link(State.TryAgain, "Try again") + Link(State.FinishSignIn, "Finish signing in")
            + Link(State.SignOut, "Sign out") + Trace(State.TraceId));
    }

    private sealed class SessionUnavailablePage : LeveePage<SessionUnavailableState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => Page(builder, "Not available just now",
            Link(State.TryAgain, "Try again") + Link(State.FinishSignIn, "Finish signing in") + Link(State.SignOut, "Sign out") + Trace(State.TraceId));
    }

    private sealed class DevelopmentSignInPage : LeveePage<DevelopmentSignInState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var signedIn = State.SignedInAs.Count == 0 ? ""
                : "<p>Signed in as " + string.Join(", ", State.SignedInAs.Select((v, i) => (i == 0 ? "" : WebUtility.HtmlEncode(v.Key) + " ") + WebUtility.HtmlEncode(v.Value))) + ".</p>";
            var error = State.Error is null ? "" : $"""<p role="alert">{WebUtility.HtmlEncode(State.Error)}</p>""";
            Page(builder, "Sign in", signedIn + error, b =>
            {
                if (State.SignOut is not null)
                {
                    b.OpenComponent<PostForm>(0);
                    b.AddComponentParameter(1, nameof(PostForm.To), State.SignOut);
                    b.AddComponentParameter(2, nameof(PostForm.ChildContent), (RenderFragment)(c => c.AddMarkupContent(0, """<button type="submit">Sign out</button>""")));
                    b.CloseComponent();
                }
                b.OpenComponent<PostForm>(3);
                b.AddComponentParameter(4, nameof(PostForm.To), State.SignIn);
                b.AddComponentParameter(5, nameof(PostForm.ChildContent), (RenderFragment)(c => c.AddMarkupContent(0,
                    string.Concat(State.Fields.Select(f => $"""<label for="field-{f.Name}">{WebUtility.HtmlEncode(f.Label)}</label><input id="field-{f.Name}" name="{f.Name}" value="{WebUtility.HtmlEncode(f.Value)}" />"""))
                    + """<button type="submit">Sign in</button>""")));
                b.CloseComponent();
            });
        }
    }
}
