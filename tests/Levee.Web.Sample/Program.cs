using Levee.Client;
using Levee.Web;
using WebSample.Components;
using Microsoft.AspNetCore.Mvc;
using WebSample.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLeveeWeb();
builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Platform"] ?? "http://platform"));

var app = builder.Build();

app.MapGet("/notes", async (LeveeClient platform, CancellationToken ct) =>
    LeveeResults.Answer(await platform.SendAsync(new ListNotes("acme"), ct), notes => LeveeResults.Fragment<NoteList>(new { Notes = notes })));

// One stream per page: each note that changes is an event the list fetches itself again on.
app.MapGet("/notes/live", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), note => LiveEvent.Changed("notes", note.Id.ToString())));

app.MapPost("/notes", ([FromForm] string? text, HttpResponse response) =>
{
    if (string.IsNullOrWhiteSpace(text))
    {
        return LeveeResults.Invalid<NoteForm>(new { Text = text, Error = "Write something first." });
    }
    response.HxToast("Saved.");
    return LeveeResults.Fragment<NoteForm>(new { Text = "" });
});

app.MapLeveeWeb<App>();

app.Run();

/// <summary>The web's entry point, for the tests' WebApplicationFactory.</summary>
public partial class Program;
