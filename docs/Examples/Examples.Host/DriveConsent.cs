using Examples.Contracts;
using Levee;
using Levee.AspNetCore;
using Levee.Generated;
using Levee.Identity;

namespace Examples.Host;

/// <summary>A member's Drive consent in an app with no web: the same one call as a web's, each step the browser's session's.</summary>
internal static class DriveConsentWithoutAWeb
{
    // begin-snippet: consent-host
    // The form's page at the member's connection, its begin there and Acme's way back, each as the browser's session (Identity's
    // cookie, never a bearer token a browser doesn't send): the page is the app's component, the routes the app's paths.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
    {
        app.MapLeveeConsent<Components.ConnectDriveForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
            "/connections/drive/callback", callback => new ConsentDrive(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal);
        return app;
    }
    // end-snippet

    public static void AddConsentRefusedPage(this WebApplicationBuilder builder)
    {
        // begin-snippet: consent-host-page
        // A consent that refused the browser is the app's page, at the refusal's status; not named, it's Levee's plain text. Naming
        // it composes Razor components, and the antiforgery the begin checks with them.
        builder.Services.AddLeveeHostPages(o => o.ConsentRefused<Components.ConsentRefused>());
        // end-snippet
    }
}
