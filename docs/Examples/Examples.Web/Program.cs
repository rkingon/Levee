using Examples.Contracts;
using Examples.Web;
using Examples.Web.Components;
using Levee.Client;
using Levee.Generated;
using Levee.Web;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

// begin-snippet: web-compose
// Pages rendered on the server, htmx's antiforgery and fragments, and the web's Vite: run by dotnet watch, built by dotnet publish,
// served ahead of the app's routes and sign-in. Every path Levee maps is the web's own, and every page its sign-in answers
// with is the web's own component, in its own layout.
builder.Services.AddLeveeWeb(o =>
{
    o.Paths.SignIn = "/sign-in";
    o.Paths.SignOut = "/sign-out";
    o.Paths.Continue = "/sign-in/continue";
    o.Paths.Guest = "/guest";
    o.Paths.LiveRecheck = "/live/recheck";
    o.Pages.SignOut<SignOut>();
    o.Pages.SignInFailed<SignInFailed>();
    o.Pages.SessionUnavailable<SessionUnavailable>();
    o.Pages.DevelopmentSignIn<DevelopmentSignIn>();
});
// end-snippet

// begin-snippet: web-client
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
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
app.MapLeveeSignIn(); // at the paths AddLeveeWeb named: a sign-out's post revokes the session's tokens, then ends the provider's session
app.MapNotes();
app.MapDriveConsent();
// The pages and fragments, antiforgery on every request but a GET; what the pages link is served ahead of all of it.
app.MapLeveeWeb<App>();
// end-snippet
app.MapFunnel();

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
