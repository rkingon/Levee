using Examples.Projection;
using Levee.AspNetCore;

namespace Examples.Host;

internal static class PartnerTextsRoutes
{
    // begin-snippet: inbound-roots-map
    // A route per root of a source over two tables: the lines' route kept as it was, the tenants' a route of its own.
    public static void MapPartnerTexts(this WebApplication app)
    {
        app.MapLeveeWebhook<PartnerTextsInbound>("/webhooks/partner/{connection}", "lines");
        app.MapLeveeWebhook<PartnerTextsInbound>("/webhooks/partner/tenants/{connection}", "tenants");
    }
    // end-snippet
}
