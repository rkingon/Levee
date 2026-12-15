using Levee.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity;

/// <summary>A page model of Levee's whose page the app may render itself: what the page says, as the app's component is given it.</summary>
internal interface IStatedPage
{
    object State();
}

/// <summary>
/// Where one of Levee's pages renders, its handler having run as it always does: the app's component where it named one
/// (<see cref="LeveeIdentityPageComponents"/>), with the status and every header the handler set; Levee's view otherwise.
/// Only a page's own rendering is replaced, never a handler's redirect, challenge or answer of its own.
/// </summary>
internal sealed class AppPages(string page, Type? component) : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not PageResult result)
        {
            return;
        }
        // The page's own links are never followed with its address, which may carry a return address or a code's flow.
        context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (component is null)
        {
            return;
        }
        object state = context.Controller switch
        {
            IStatedPage stated => stated.State(),
            _ => page switch
            {
                nameof(LeveeIdentityPageComponents.Lockout) => new LockoutState(),
                nameof(LeveeIdentityPageComponents.AccessDenied) => new AccessDeniedState(),
                nameof(LeveeIdentityPageComponents.SignedOut) => new SignedOutState(),
                _ => throw new InvalidOperationException($"The {page} page has no state to render the app's component with."),
            },
        };
        context.Result = new Rendered(component, state, result.StatusCode ?? context.HttpContext.Response.StatusCode);
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    private sealed class Rendered(Type page, object state, int status) : IActionResult
    {
        public Task ExecuteResultAsync(ActionContext context) => LeveePages.RenderAsync(context.HttpContext, page, state, status);
    }

    /// <summary>A form to <paramref name="action"/>, a page's handler's address as <c>Url.Page</c> wrote it, its mount included.</summary>
    public static PostTarget Form(HttpContext http, string? action, params (string Name, string? Value)[] fields) =>
        PostTarget.Form(http, Routed(action), fields.Select(f => KeyValuePair.Create(f.Name, f.Value ?? "")));

    /// <summary>
    /// A passkey's form: the hidden field its ceremony writes the credential to, and the attributes <see cref="PasskeyScript"/>
    /// reads, <paramref name="mode"/> <c>get</c> or <c>create</c> and where its options are asked.
    /// </summary>
    public static PostTarget Passkey(HttpContext http, string? action, string mode, string? options, params (string Name, string? Value)[] fields) =>
        PostTarget.Form(http, Routed(action), [new("Credential", ""), .. fields.Select(f => KeyValuePair.Create(f.Name, f.Value ?? ""))],
            [new("data-passkey", mode), new("data-options", Routed(options))]);

    // Every handler a page's form posts to is one of the pages' own, routed wherever the page is.
    private static string Routed(string? address) => address ?? throw new InvalidOperationException("A sign-in page's handler has no route.");
}

/// <summary>
/// The browser's side of a passkey: on a page with a passkey's form (<see cref="LoginState.Passkey"/>,
/// <see cref="RegisterState.Passkey"/>, <see cref="PasskeysState.Add"/>), anywhere on it. Its submit asks the form's options,
/// runs the browser's ceremony and posts the form with the credential; a cancellation or a failure is written into the
/// form's <c>[role="alert"]</c> element, where it has one.
/// </summary>
public sealed class PasskeyScript : ComponentBase
{
    // Delegated from the document, so the forms may come before or after it, and installed once however often it's rendered.
    internal const string Markup = """
        <script>
            (() => {
                if (window.leveePasskeys) return;
                window.leveePasskeys = true;
                const b64 = (buffer) => btoa(String.fromCharCode(...new Uint8Array(buffer))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
                const bytes = (text) => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0));
                const creation = (o) => PublicKeyCredential.parseCreationOptionsFromJSON ? PublicKeyCredential.parseCreationOptionsFromJSON(o)
                    : { ...o, challenge: bytes(o.challenge), user: { ...o.user, id: bytes(o.user.id) }, excludeCredentials: (o.excludeCredentials ?? []).map((c) => ({ ...c, id: bytes(c.id) })) };
                const request = (o) => PublicKeyCredential.parseRequestOptionsFromJSON ? PublicKeyCredential.parseRequestOptionsFromJSON(o)
                    : { ...o, challenge: bytes(o.challenge), allowCredentials: (o.allowCredentials ?? []).map((c) => ({ ...c, id: bytes(c.id) })) };
                const json = (c) => c.toJSON ? c.toJSON() : {
                    id: c.id, rawId: b64(c.rawId), type: c.type, clientExtensionResults: c.getClientExtensionResults(), authenticatorAttachment: c.authenticatorAttachment,
                    response: Object.fromEntries(['clientDataJSON', 'attestationObject', 'authenticatorData', 'signature', 'userHandle']
                        .filter((k) => c.response[k]).map((k) => [k, b64(c.response[k])]).concat(c.response.getTransports ? [['transports', c.response.getTransports()]] : [])),
                };
                document.addEventListener('submit', async (event) => {
                    const form = event.target;
                    if (!(form instanceof HTMLFormElement) || !form.matches('form[data-passkey]') || form.dataset.ready) return;
                    event.preventDefault();
                    const alert = form.querySelector('[role="alert"]');
                    try {
                        // The form as it is, its antiforgery token among its fields, whatever the Host names it.
                        const answer = await fetch(form.dataset.options, { method: 'POST', body: new FormData(form) });
                        if (!answer.ok) throw new Error(await answer.text() || 'The passkey couldn\'t be started.');
                        const options = await answer.json();
                        const credential = form.dataset.passkey === 'create'
                            ? await navigator.credentials.create({ publicKey: creation(options) })
                            : await navigator.credentials.get({ publicKey: request(options) });
                        form.querySelector('input[name="Credential"]').value = JSON.stringify(json(credential));
                        form.dataset.ready = '1';
                        form.requestSubmit();
                    } catch (error) {
                        if (alert) alert.textContent = error.name === 'NotAllowedError' ? 'The passkey was cancelled.' : error.message;
                    }
                });
            })();
        </script>
        """;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddMarkupContent(0, Markup);
    }
}
