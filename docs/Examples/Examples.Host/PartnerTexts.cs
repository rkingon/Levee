using Examples.Projection;
using Levee.Generated;

namespace Examples.Host;

internal static class PartnerTextsRoutes
{
    // begin-snippet: inbound-roots-map
    // A route per root of a source over two tables: the lines' route kept as it was, the tenants' a route of its own.
    public static LeveeHostOptions PartnerTexts(this LeveeHostOptions host) => host
        .Webhook<PartnerTextsInbound>("/webhooks/partner/{connection}", "lines")
        .Webhook<PartnerTextsInbound>("/webhooks/partner/tenants/{connection}", "tenants");
    // end-snippet
}
