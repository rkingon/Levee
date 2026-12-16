using Examples.Contracts;
using Levee.Web;

namespace Examples.Web;

/// <summary>The member's browser's side of connecting their Acme Drive: the form that begins it, and the vendor's way back.</summary>
internal static class DriveConsentEndpoints
{
    // begin-snippet: consent-web
    // Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
    {
        // The form's POST: the connect operation sent, the browser on to Acme, and back to the page as the browser reads it,
        // under the web's mount, the tenant escaped as the one segment it came in as. The begin checks the form's token
        // itself, so a form that expired is the app's page.
        app.MapPost("/{tenant}/drive/{connection:guid}/connect", (string tenant, Guid connection, HttpContext http) =>
            LeveeConsent.Begin(new ConnectDrive(connection, tenant), $"{http.Request.PathBase}/{Uri.EscapeDataString(tenant)}/drive/{connection}"))
            .DisableAntiforgery();

        // Acme's way back, the redirect URI's path: checked against this browser's attempt, then finished.
        app.MapLeveeConsent("/connections/drive/callback", callback => new ConsentDrive(callback));
        return app;
    }
    // end-snippet
}
