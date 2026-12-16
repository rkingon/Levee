using Examples.Contracts;
using Levee.Identity;

namespace Examples.Host;

internal static class Connectors
{
    // begin-snippet: third-party-clients
    // Third-party clients (an MCP connector) a member lets act for them: every URL they're told is the Host's public https
    // origin (Identity:Issuer; in Development, its https launch URL).
    public static LeveeIdentityOptions TakeConnectors(this LeveeIdentityOptions o, WebApplicationBuilder builder)
    {
        o.Issuer = builder.Configuration["Identity:Issuer"] is { Length: > 0 } issuer ? new Uri(issuer) : null;
        return o.ThirdPartyClients();
    }
    // end-snippet

    // begin-snippet: third-party-clients-named
    // As above, each tenant named by the app's own read where a member picks one, and in Development a connector's
    // metadata document served from this machine.
    public static LeveeIdentityOptions TakeNamedConnectors(this LeveeIdentityOptions o, WebApplicationBuilder builder)
    {
        o.Issuer = builder.Configuration["Identity:Issuer"] is { Length: > 0 } issuer ? new Uri(issuer) : null;
        return o.ThirdPartyClients(t => t.PartitionNames(tenant => new NameTenant(tenant)), localhost: builder.Environment.IsDevelopment());
    }
    // end-snippet
}
