using System.Security.Claims;
using Examples.Contracts;
using Levee.Client;
using Levee.Web;
using Microsoft.AspNetCore.Mvc;

namespace Examples.Web;

/// <summary>A funnel's first answer, made as a guest, and where its sign-in lands.</summary>
internal static class FunnelEndpoints
{
    public static IEndpointRouteBuilder MapFunnel(this IEndpointRouteBuilder app)
    {
        // begin-snippet: web-guest
        // The funnel's first answer: the visitor becomes a guest here, server-to-server, never via the provider's pages, and this same
        // request's call already carries the guest's token. Browsing before it made nothing.
        app.MapPost("/try", async ([FromForm(Name = GuestKey.Field)] Guid key, HttpContext http, LeveeClient platform, CancellationToken ct) =>
        {
            if (await http.SignInAsGuestAsync(ct) is { IsSuccess: false } refused)
            {
                return LeveeResults.Failure(refused.Error!);
            }
            // A guest's partition is its own subject.
            var partition = http.User.FindFirstValue("sub")!;
            // The form's key is the note's id and its write's key: the form sent again after its answer was lost writes it once.
            return LeveeResults.Answer(await platform.SendAsync(new CreateNote(key, partition, "My first note"), key.ToString(), ct),
                _ => Results.LocalRedirect($"~/{partition}/notes"));
        });
        // end-snippet

        // begin-snippet: web-first-party-sign-in
        // The funnel's own sign-in, server to server: the phone its page collected gets a code, and the code its page collected signs
        // the person in (the account found or made, the guest's notes merged into it, the session written), never via the provider's pages.
        // The code's page names its flow, so a second tab sending another code never answers for this one.
        app.MapPost("/start/phone", async ([FromForm] string phone, HttpContext http, CancellationToken ct) =>
            await http.SendSignInCodeAsync(phone, ct) switch
            {
                { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
                var sent => Results.LocalRedirect($"~/start/code?flow={Uri.EscapeDataString(sent.Value.Flow)}"),
            });
        app.MapPost("/start/code", async ([FromForm] string code, [FromForm] string? flow, HttpContext http, CancellationToken ct) =>
            await http.SignInWithCodeAsync(code, flow, ct) is { IsSuccess: false } refused
                ? LeveeResults.Failure(refused.Error!)
                : Results.LocalRedirect("~/welcome"));
        // end-snippet

        // begin-snippet: web-sign-out-landing
        // Where the sign-in lands: the app's own rule, checked once the person signed in, never in the sign-in decision. Someone in
        // no tenant isn't signed in here: signed out, the provider's session with the web's, and sent on.
        app.MapGet("/welcome", async (HttpContext http, LeveeClient platform, CancellationToken ct) => await platform.SendAsync(new MyTenants(), ct) switch
        {
            // The platform not answering is no answer about the person: the page says so, and nobody is signed out.
            { IsSuccess: false } failed => LeveeResults.Failure(failed.Error!),
            { Value.Count: > 0 } => Results.LocalRedirect("~/notes"),
            _ => LeveeSignIn.SignOut($"{http.Request.PathBase}/no-tenant"),
        });
        // end-snippet

        return app;
    }
}
