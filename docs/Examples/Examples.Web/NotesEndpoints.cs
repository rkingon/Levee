using Examples.Contracts;
using Examples.Web.Components;
using Levee.Client;
using Levee.Web;
using Microsoft.AspNetCore.Mvc;

namespace Examples.Web;

/// <summary>What the notes page asks of the server once it's shown: each answer an operation the platform answered, rendered.</summary>
internal static class NotesEndpoints
{
    public static IEndpointRouteBuilder MapNotes(this IEndpointRouteBuilder app)
    {
        // begin-snippet: web-fragment
        // The operation sent as the page's caller; its answer rendered as a fragment, its failure as the browser should see it.
        app.MapGet("/{tenant}/notes/list", async (string tenant, LeveeClient platform, CancellationToken ct) =>
            LeveeResults.Answer(await platform.SendAsync(new ListNotes(tenant), ct), notes => LeveeResults.Fragment<NoteList>(new { Notes = notes })));
        // end-snippet

        // The activity page's chart, which it asks for once it's shown, so the page never waits on the platform.
        app.MapGet("/{tenant}/notes/activity", async (string tenant, LeveeClient platform, CancellationToken ct) =>
            LeveeResults.Answer(await platform.SendAsync(new ListNotes(tenant), ct), notes => LeveeResults.Fragment<NoteActivity>(new { Notes = notes })));

        // begin-snippet: web-form
        // Refused by the web or by the platform, the form comes back as it was sent, answered 422, saying what's wrong.
        app.MapPost("/{tenant}/notes", async (string tenant, [FromForm] Guid id, [FromForm] string? text, LeveeClient platform, HttpResponse response,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return LeveeResults.Invalid<NoteForm>(new { Tenant = tenant, Id = id, Text = text, Error = "Write something first." });
            }
            var created = await platform.SendAsync(new CreateNote(id, tenant, text), ct);
            return LeveeResults.Answer(created,
                _ =>
                {
                    response.HxToast("Saved.");
                    return LeveeResults.Fragment<NoteForm>(new { Tenant = tenant });
                },
                invalid: refused => LeveeResults.Invalid<NoteForm>(new { Tenant = tenant, Id = id, Text = text, Error = refused.Message }));
        });
        // end-snippet

        // begin-snippet: web-live
        // One stream per page, as its caller: each note that changes is an event the list fetches itself again on.
        app.MapGet("/{tenant}/notes/live", (string tenant, LeveeClient platform) =>
            platform.Live(new WatchNotes(tenant), note => LiveEvent.Changed("notes", note.Id.ToString())));
        // end-snippet

        return app;
    }
}
