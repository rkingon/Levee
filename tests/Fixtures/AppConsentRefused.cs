using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Components.Rendering;

namespace Levee.Fixtures;

/// <summary>An app's page for a consent's refusal, whose markup says what its state holds, where a test reads it.</summary>
internal sealed class AppConsentRefused : LeveePage<ConsentRefusedState>
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) =>
        builder.AddMarkupContent(0, $"""
            <!DOCTYPE html><html lang="en"><head><title>Not connected</title></head><body><h1>Not connected</h1>
            <p id="refusal">{State.Refusal}</p><p id="retryable">{State.Retryable}</p>
            <p><a id="back" href="{WebUtility.HtmlEncode(State.Back)}">Back</a></p><p><code id="trace">{WebUtility.HtmlEncode(State.TraceId)}</code></p>
            <p><code id="reason">{WebUtility.HtmlEncode(State.Reason ?? "")}</code></p></body></html>
            """);
}
