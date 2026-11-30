using Levee.Client;
using Levee.Web;
using WebSample;
using WebSample.Components;
using WebSample.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLeveeWeb();
builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"] ?? "http://platform"));

var app = builder.Build();

// One stream per page: each change pushes the list, rendered as the page's caller.
app.MapGet("/notes/live", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Push(NoteEvents.Changed, NoteList.For())));

// A page that follows its stream by signals instead, fetching the list again on each.
app.MapGet("/notes/signals", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Changed(NoteEvents.Changed)));

// The pages, and each fragment (NoteList, SaveNote, Archive) at its route.
app.MapLeveeWeb<App>();

app.Run();

/// <summary>The web's entry point, for the tests' WebApplicationFactory.</summary>
public partial class Program;

namespace WebSample
{
    /// <summary>The home page's stream's events, and what a save tells the page, named once for both sides.</summary>
    internal static class NoteEvents
    {
        public static SseEvent Changed { get; } = new("notes");

        public static readonly HxEvent<NoteSaved> Saved = new("note-saved");
    }

    /// <summary>What a save tells an element: the note, and the words it holds.</summary>
    internal sealed record NoteSaved(string Text, int Words, IReadOnlyList<string> Tags, NoteAuthor? By);

    internal sealed record NoteAuthor(string Name, bool Member);
}
