using Levee.Client;
using Levee.Web;
using WebSample;
using WebSample.Components;
using WebSample.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLeveeWeb();
builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Platform"] ?? "http://platform"));

var app = builder.Build();

// One stream per page: each note that changes is an event the list fetches itself again on.
app.MapGet("/notes/live", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), note => LiveEvent.Changed(NoteEvents.Changed.Name, note.Id.ToString())));

// The pages, and each fragment (NoteList, SaveNote, Archive) at its route.
app.MapLeveeWeb<App>();

app.Run();

/// <summary>The web's entry point, for the tests' WebApplicationFactory.</summary>
public partial class Program;

namespace WebSample
{
    /// <summary>The home page's stream's events, named once for the stream and the region that follows it.</summary>
    internal static class NoteEvents
    {
        public static SseEvent Changed { get; } = new("notes");
    }
}
