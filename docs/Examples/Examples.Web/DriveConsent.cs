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
        // The form's POST (its antiforgery token checked): the connect operation sent, the browser on to Acme, and back to the
        // page as the browser reads it, under the web's mount.
        app.MapPost("/{tenant}/drive/{connection:guid}/connect", (string tenant, Guid connection, HttpContext http) =>
            LeveeConsent.Begin(new ConnectDrive(connection, tenant), $"{http.Request.PathBase}/{tenant}/drive/{connection}"));

        // Acme's way back, the redirect URI's path: checked against this browser's attempt, then finished.
        app.MapLeveeConsent("/connections/drive/callback", callback => new ConsentDrive(callback));
        return app;
    }
    // end-snippet
}
