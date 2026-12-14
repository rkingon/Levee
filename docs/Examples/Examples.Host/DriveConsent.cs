using Examples.Contracts;
using Levee;
using Levee.AspNetCore;

namespace Examples.Host;

/// <summary>A member's Drive consent in an app with no web: the same two routes, each sent as the caller the browser's session makes.</summary>
internal static class DriveConsentWithoutAWeb
{
    // begin-snippet: consent-host
    // The browser's session is the caller (Identity's cookie, never a bearer token a browser doesn't send), and the routes are the web's.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app, Func<HttpContext, ValueTask<Principal?>> session)
    {
        app.MapPost("/{tenant}/drive/{connection:guid}/connect", (string tenant, Guid connection) =>
            LeveeConsent.Begin(new ConnectDrive(connection, tenant), $"/{tenant}/drive/{connection}", session));
        app.MapLeveeConsent("/connections/drive/callback", callback => new ConsentDrive(callback), session);
        return app;
    }
    // end-snippet
}
