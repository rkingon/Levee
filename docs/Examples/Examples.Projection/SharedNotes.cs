using Examples.Contracts;
using Levee;
using Levee.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Examples.Projection;

public static class SharedNotes
{
    // begin-snippet: share-link-route
    // A note's share link: its caller is the link the delegate verified from the token in its path, so the access policy
    // decides what it opens, and no input carries the token.
    public static RouteGroupBuilder MapSharedNote(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        var shared = endpoints.MapLeveeApi("/shared", caller, document: "shared");
        shared.MapGet("/{tenant}/{note:guid}/{token}", (string tenant, Guid note) => new GetNote(note, tenant));
        return shared;
    }
    // end-snippet
}
