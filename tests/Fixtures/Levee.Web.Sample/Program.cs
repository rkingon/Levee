using System.Security.Claims;
using Levee.Client;
using Levee.Generated;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using WebSample;
using WebSample.Components;
using WebSample.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLeveeWeb(o => o.Paths.LiveRecheck = "/live/recheck");
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"] ?? "http://platform"))
    .AddHttpMessageHandler<ForwardCaller>();
builder.Services.AddTransient<ForwardCaller>().AddHttpContextAccessor();
// The app's own sign-in, a cookie: who a page and its stream are for.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();

var app = builder.Build();
app.UseAuthentication();

// Signs the browser in as the subject named, standing in for the app's identity provider.
app.MapGet("/sign-in/{subject}", async (string subject, HttpContext http) =>
{
    await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Text($"Signed in as {subject}.");
});

// One stream per page: each change pushes the list, rendered as the page's caller.
app.MapGet("/notes/live", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Push(NoteEvents.Changed, NoteList.For())));

// A page that follows its stream by signals instead, fetching the list again on each.
app.MapGet("/notes/signals", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Changed(NoteEvents.Changed)));

// The pages, and each fragment (NoteList, SaveNote, Archive) at its route.
app.MapLeveeWeb<App>();

app.Run();

/// <summary>The web's entry point, for the tests' WebApplicationFactory.</summary>
public partial class Program;

/// <summary>Who each platform call is for, as the platform would read it from a forwarded credential: the signed-in subject.</summary>
internal sealed class ForwardCaller(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext?.User.FindFirst("sub")?.Value is { } subject)
        {
            request.Headers.Authorization = new("Bearer", subject);
        }
        return base.SendAsync(request, cancellationToken);
    }
}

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
