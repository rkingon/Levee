using Examples.Contracts;
using Levee.Identity;

namespace Examples.Host;

internal static class Connectors
{
    // begin-snippet: third-party-clients
    // Third-party clients (an MCP connector) a member lets act for them: every URL they're told is the Host's public https
    // origin (Identity:Issuer; in Development, its https launch URL), a tenant is named on the consent page by the app's own
    // read, and in Development a connector's metadata document may be served from this machine.
    public static LeveeIdentityOptions TakeConnectors(this LeveeIdentityOptions o, WebApplicationBuilder builder)
    {
        o.Issuer = builder.Configuration["Identity:Issuer"] is { Length: > 0 } issuer ? new Uri(issuer) : null;
        return o.ThirdPartyClients(t => t.PartitionNames(tenant => new NameTenant(tenant)), localhost: builder.Environment.IsDevelopment());
    }
    // end-snippet
}
