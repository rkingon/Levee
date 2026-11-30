using Examples.Contracts;
using Levee.Client;
using Levee.Web;

namespace Examples.Web;

// begin-snippet: web-live-event
/// <summary>The notes page's stream's events, named once for the stream that sends them and the regions that follow them.</summary>
internal static class NoteEvents
{
    public static SseEvent Changed { get; } = new("notes");
}
// end-snippet

/// <summary>What the notes page opens beside its fragments: its one stream.</summary>
internal static class NotesEndpoints
{
    public static IEndpointRouteBuilder MapNotes(this IEndpointRouteBuilder app)
    {
        // begin-snippet: web-live
        // One stream per page, as its caller: each note that changes is an event the list fetches itself again on.
        app.MapGet("/{tenant}/notes/live", (string tenant, LeveeClient platform) =>
            platform.Live(new WatchNotes(tenant), note => LiveEvent.Changed(NoteEvents.Changed.Name, note.Id.ToString())));
        // end-snippet

        return app;
    }
}
