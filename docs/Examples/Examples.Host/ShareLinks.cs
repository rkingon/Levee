using Examples.Composition;
using Levee;

namespace Examples.Host;

// begin-snippet: share-link-caller
// Where the app keeps the links it issued: whether a token opens a note, until the link is revoked or expires.
internal interface IShareLinks
{
    ValueTask<bool> OpensAsync(string tenant, Guid note, string token, CancellationToken ct);
}

internal static class ShareLinks
{
    // Null, for a token that opens nothing, answers 401.
    public static async ValueTask<Principal?> CallerAsync(HttpContext http) =>
        http.GetRouteValue("tenant") is string tenant
        && Guid.TryParse(http.GetRouteValue("note") as string, out var note)
        && http.GetRouteValue("token") is string token
        && await http.RequestServices.GetRequiredService<IShareLinks>().OpensAsync(tenant, note, token, http.RequestAborted)
            ? new NoteLink(tenant, note)
            : null;
}
// end-snippet
