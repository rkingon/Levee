using Examples.Contracts;
using Examples.Web.Components;
using Levee.Web;

namespace Examples.Web;

/// <summary>The member's browser's side of connecting their Acme Drive: the page whose form begins it, and the vendor's way back.</summary>
internal static class DriveConsentEndpoints
{
    // begin-snippet: consent-web
    // Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back. The
    // form's page is the web's own, at the member's connection; its POST there sends the connect operation, from the route's
    // values, and the browser comes back to that page. Acme's way back is the redirect URI's path.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
    {
        app.MapLeveeConsent<DriveConsentForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
            "/connections/drive/callback", callback => new ConsentDrive(callback));
        return app;
    }
    // end-snippet

    // begin-snippet: agent-consent-web
    // An owner connects one of the tenant's agents: the same one call, its begin and its finish both consenting for the agent
    // (LEVEE254), the form's page at the agent's connection and Acme's way back its own path.
    public static IEndpointRouteBuilder MapAgentDriveConsent(this IEndpointRouteBuilder app)
    {
        app.MapLeveeConsent<DriveConsentForm>("/{tenant}/agents/{agent:guid}/drive/{connection:guid}",
            (string tenant, Guid agent, Guid connection) => new ConnectAgentDrive(tenant, agent, connection),
            "/connections/agent-drive/callback", callback => new ConsentAgentDrive(callback));
        return app;
    }
    // end-snippet
}
