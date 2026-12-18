using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.Fixtures;

/// <summary>
/// An app's page whose form begins a consent, in its own layout (<c>id="layout"</c>), its markup saying what its state holds
/// where a test reads it: the form's action and token, or the same-site step's link.
/// </summary>
internal sealed class AppConsentForm : LeveePage<ConsentFormState>
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) => Render(builder, State, "Connect");

    /// <summary>The page, titled <paramref name="title"/>, as each vendor's form words it.</summary>
    internal static void Render(RenderTreeBuilder builder, ConsentFormState state, string title)
    {
        builder.AddMarkupContent(0, $"""<!DOCTYPE html><html lang="en"><head><title>{title}</title></head><body><p id="layout">the app's</p>""");
        if (state.Connect is { } connect)
        {
            builder.OpenComponent<PostForm>(1);
            builder.AddComponentParameter(2, nameof(PostForm.To), connect);
            builder.AddComponentParameter(3, "id", "connect");
            builder.AddComponentParameter(4, nameof(PostForm.ChildContent), (RenderFragment)(b => b.AddMarkupContent(0, "<button>Connect</button>")));
            builder.CloseComponent();
        }
        else
        {
            builder.AddMarkupContent(5, $"""<a id="continue" href="{WebUtility.HtmlEncode(state.Continue)}">Continue</a>""");
        }
        builder.AddMarkupContent(6, "</body></html>");
    }
}

/// <summary>A second vendor's form, worded for it, beginning a consent mapped beside the first.</summary>
internal sealed class OtherConsentForm : LeveePage<ConsentFormState>
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) => AppConsentForm.Render(builder, State, "Install");
}
