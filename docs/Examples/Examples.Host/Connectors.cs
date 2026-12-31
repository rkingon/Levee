using Examples.Contracts;
using Levee.Identity;

namespace Examples.Host;

internal static class Connectors
{
    // begin-snippet: third-party-clients
    // Third-party clients (an MCP connector) a member lets act for them: every URL they're told is the Host's public https
    // origin, Identity:Issuer (in Development, its https launch URL).
    public static LeveeIdentityOptions TakeConnectors(this LeveeIdentityOptions o) => o.ThirdPartyClients();
    // end-snippet

    // begin-snippet: third-party-clients-named
    // As above, each tenant named by the app's own read where a member picks one, and in Development a connector's
    // metadata document served from this machine; and the platform's staff connecting clients of their own (TakeStaffConnections).
    public static LeveeIdentityOptions TakeNamedConnectors(this LeveeIdentityOptions o, WebApplicationBuilder builder) =>
        o.ThirdPartyClients(t => t.PartitionNames(tenant => new NameTenant(tenant)).TakeStaffConnections(), localhost: builder.Environment.IsDevelopment());
    // end-snippet

    // begin-snippet: third-party-clients-subscopes
    // A client acting at one of a tenant's modes: consent offers acme, acme:live and acme:test, the member choosing one key.
    public static LeveeIdentityOptions TakeConnectorsInModes(this LeveeIdentityOptions o) =>
        o.ThirdPartyClients(t => t.Subscopes("live", "test").PartitionNames(tenant => new NameTenant(tenant)));
    // end-snippet

    // begin-snippet: third-party-clients-subscopes-only
    // As above, where a tenant's work runs in its modes alone: consent offers acme:live and acme:test, never acme.
    public static LeveeIdentityOptions TakeConnectorsInModesAlone(this LeveeIdentityOptions o) =>
        o.ThirdPartyClients(t => t.SubscopesOnly("live", "test").PartitionNames(tenant => new NameTenant(tenant)));
    // end-snippet

    // begin-snippet: third-party-clients-whole-organizations
    // A member connecting a client to a whole organization of theirs, every project in it and its own level: offered by the
    // organization's name, never its key, the member picking it or a project.
    public static LeveeIdentityOptions TakeWholeOrganizations(this LeveeIdentityOptions o) =>
        o.ThirdPartyClients(t => t.Subscopes("live", "test").PartitionNames(tenant => new NameTenant(tenant))
            .ParentConnections().ParentNames(organization => new NameOrganization(organization)));
    // end-snippet

    // begin-snippet: staff-connections
    // The platform's staff connecting a client of their own (any MCP client), for the words the resource offers staff: each
    // connection begun by a sign-in of its own, under their staff grant. An hour and no refresh unless set otherwise, as here
    // a working day's, kept going by refresh tokens.
    public static LeveeThirdPartyClients TakeStaffConnections(this LeveeThirdPartyClients t) =>
        t.Staff(s => s.Refreshes(TimeSpan.FromHours(8)));
    // end-snippet
}
