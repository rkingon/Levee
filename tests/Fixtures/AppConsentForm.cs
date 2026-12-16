using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.Fixtures;

/// <summary>An app's page whose form begins a consent, its antiforgery token rendered by the component that renders a web's.</summary>
internal sealed class AppConsentForm : ComponentBase
{
    [Parameter, EditorRequired]
    public string Action { get; set; } = "";

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "form");
        builder.AddAttribute(1, "method", "post");
        builder.AddAttribute(2, "action", Action);
        builder.OpenComponent<AntiforgeryToken>(3);
        builder.CloseComponent();
        builder.CloseElement();
    }
}
