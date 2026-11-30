using Examples.Contracts;
using Levee.Client;
using Examples.Web.Components;
using Levee.Web;

namespace Examples.Web;

// begin-snippet: web-live-event
/// <summary>The notes page's events, named once for the side that sends them and the side that follows them.</summary>
internal static class NoteEvents
{
    /// <summary>The page's stream's: the list, pushed as it changes.</summary>
    public static SseEvent Changed { get; } = new("notes");

    /// <summary>A response's, to the element that says what was saved.</summary>
    public static readonly HxEvent<NoteSaved> Saved = new("note-saved");
}

/// <summary>What a save tells the page: a record of what TypeScript reads as it's sent, typed for it by the build.</summary>
internal sealed record NoteSaved(Guid Id, string Text, DateTimeOffset At);
// end-snippet

/// <summary>What the notes page opens beside its fragments: its one stream.</summary>
internal static class NotesEndpoints
{
    public static IEndpointRouteBuilder MapNotes(this IEndpointRouteBuilder app)
    {
        // begin-snippet: web-live
        // One stream per page, as its caller: each change renders the list as the page's caller and pushes it.
        app.MapGet("/{tenant}/notes/live", (string tenant, LeveeClient platform) =>
            platform.Live(new WatchNotes(tenant), LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))));
        // end-snippet

        return app;
    }
}
