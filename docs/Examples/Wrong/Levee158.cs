// fires: LEVEE158
// role: Web
using Levee.Web;
using Microsoft.AspNetCore.Components;

namespace Examples.Wrong.Levee158;

// begin-snippet: levee158-wrong
// Wrong: the form posts its fields, and no field is ever a RenderFragment, so Footer is never set when it's posted to.
[Fragment("/{tenant}/notes/rename", Method = FragmentMethod.Post)]
public sealed partial class RenameNote : ComponentBase
{
    [Parameter] public string Tenant { get; set; } = "";

    [Parameter] public string? Text { get; set; }

    [Parameter] public RenderFragment? Footer { get; set; }
}
// end-snippet
