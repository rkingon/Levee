using System.ComponentModel;
using Examples.Contracts;
using Levee;
using Levee.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Examples.Projection;

// begin-snippet: public-api-body
// The body a route reads, the Projection's own: its id chosen by the client, so a retry under its key is the same request.
public sealed record NewNote([property: Description("The note's id, chosen by the client.")] Guid Id,
    [property: Description("What the note says.")] string Text);
// end-snippet

public static class NotesApi
{
    // begin-snippet: public-api-routes
    // The app's public routes: each handler returns the operation it sends, and the dispatcher answers it.
    public static RouteGroupBuilder MapNotesApi(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
    {
        var api = endpoints.MapLeveeApi("/v1", caller, document: "public");
        api.MapGet("/tenants/{tenant}/notes/count", (string tenant) => new CountNotes(tenant));
        api.MapPost("/tenants/{tenant}/notes", (string tenant, LeveeBody<NewNote> note) => new CreateNote(note.Value.Id, tenant, note.Value.Text))
            .Created((NoteView created, HttpRequest request) => $"{request.PathBase}{request.Path}/{created.Id}")
            .Translates("notes.too_long", "note.too_long"); // the code clients built before its rename still branch on
        return api;
    }
    // end-snippet
}
