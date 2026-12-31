using Examples.Contracts;
using Examples.Web;
using Examples.Web.Components;
using Levee.Assistant;
using Levee.Client;
using Levee.Generated;
using Levee.Web;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// begin-snippet: web-compose
// Pages rendered on the server, htmx's antiforgery and fragments, and the web's Vite: run by dotnet watch, built by dotnet publish,
// served ahead of the app's routes and sign-in. Every page its sign-in and a consent answer with is the web's own component,
// in its own layout; it answers at /sign-in, /sign-out, /sign-in/continue, /guest and /live/recheck unless o.Paths moves one.
builder.Services.AddLeveeWeb(o =>
{
    o.Pages.SignOut<SignOut>();
    o.Pages.SignInFailed<SignInFailed>();
    o.Pages.SessionUnavailable<SessionUnavailable>();
    o.Pages.DevelopmentSignIn<DevelopmentSignIn>();
    o.Pages.ConsentRefused<ConsentRefused>();
});
// end-snippet

// begin-snippet: web-client
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
// end-snippet

// begin-snippet: assistant-compose
// The person's operations as tools, each call the platform's to judge as them. Every write asks first here: the app's choice.
builder.Services.AddLeveeAssistant(o => o.RequiresApproval = d => !d.ReadOnly);
// The app's model, its tool calls run as a reply asks for them; Assistant.Model stands in for the app's provider's own client.
builder.Services.AddChatClient(Assistant.Model).UseFunctionInvocation();
// end-snippet

// begin-snippet: web-sign-in
// The session is the web's: its cookie over the identity provider (Identity:Authority, ClientId, ClientSecret), its access
// token refreshed as it goes on and revoked as it signs out, which ForwardAccessToken sends.
builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
// end-snippet
builder.Services.AddAuthorization();

// begin-snippet: web-key-ring
// The key ring is the framework's own state (antiforgery, cookies), not the app's: the web keeps it itself.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["Keys:Directory"]!))
    .ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(builder.Configuration["Keys:Certificate"]!, builder.Configuration["Keys:Password"]));
// end-snippet

var app = builder.Build();

// begin-snippet: web-send
// What a page shows, the platform answered: the web reads nothing of its own.
app.MapGet("/players/{id:guid}", async (Guid id, LeveeClient platform, CancellationToken ct) =>
    await platform.SendAsync(new GetPlayer(id), ct) is { IsSuccess: true } player ? Results.Text(player.Value.Name) : Results.NotFound());
// end-snippet

// begin-snippet: web-map
app.UseAuthentication();
app.UseAuthorization();
app.MapLeveeSignIn(); // a post to /sign-out: the session's tokens revoked, then the provider's session ended
app.MapNotes();
app.MapDriveConsent();
app.MapAgentDriveConsent();
// The pages and fragments, antiforgery on every request but a GET; what the pages link is served ahead of all of it.
app.MapLeveeWeb<App>();
// end-snippet
app.MapFunnel();
app.MapAssistant();

app.Run();

// begin-snippet: web-forward-token
// The platform makes the caller from the token, so the web never decides who it is.
internal sealed class ForwardAccessToken(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } http && await http.GetTokenAsync("access_token") is { } token)
        {
            request.Headers.Authorization = new("Bearer", token);
        }
        return await base.SendAsync(request, cancellationToken);
    }
}
// end-snippet
