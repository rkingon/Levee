using System.Text.Encodings.Web;
using Examples.Contracts;
using Levee;
using Levee.AspNetCore;
using Levee.Generated;
using Levee.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;

namespace Examples.Host;

/// <summary>A member's Drive consent in an app with no web: the same two routes, and the page whose form begins it, each the browser's session's.</summary>
internal static class DriveConsentWithoutAWeb
{
    // begin-snippet: consent-host
    // The browser's session is the caller (Identity's cookie, never a bearer token a browser doesn't send), and the routes are the web's.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
    {
        // The page with the form: it requires the session, so the token it renders is the one the begin checks.
        app.MapGet("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection, HttpContext http, IAntiforgery antiforgery) =>
        {
            var token = antiforgery.GetAndStoreTokens(http);
            var action = HtmlEncoder.Default.Encode($"{http.Request.PathBase}/{tenant}/drive/{connection}/connect");
            return Results.Content($"""
                <form method="post" action="{action}">
                  <input type="hidden" name="{HtmlEncoder.Default.Encode(token.FormFieldName)}" value="{HtmlEncoder.Default.Encode(token.RequestToken!)}">
                  <button>Connect Drive</button>
                </form>
                """, "text/html");
        }).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = LeveeIdentitySession.Scheme });

        // Back to that page, as the browser reads it: under the Host's mount.
        app.MapPost("/{tenant}/drive/{connection:guid}/connect", (string tenant, Guid connection, HttpContext http) =>
            LeveeConsent.Begin(new ConnectDrive(connection, tenant), $"{http.Request.PathBase}/{tenant}/drive/{connection}",
                LeveeIdentitySession.Scheme, LeveeSignIn.Principal));
        app.MapLeveeConsent("/connections/drive/callback", callback => new ConsentDrive(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal);
        return app;
    }
    // end-snippet

    public static void AddConsentRefusedPage(this WebApplicationBuilder builder)
    {
        // begin-snippet: consent-host-page
        // A consent that refused the browser is the app's page, at the refusal's status; not named, it's Levee's plain text.
        builder.Services.AddLeveeHostPages(o => o.ConsentRefused<Components.ConsentRefused>());
        // end-snippet
    }
}
