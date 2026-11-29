using Examples.Contracts;
using Levee.Client;
using Microsoft.AspNetCore.Authentication;

var builder = WebApplication.CreateBuilder(args);

// begin-snippet: web-client
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
// end-snippet

var app = builder.Build();

// begin-snippet: web-send
// What a page shows, the platform answered: the web reads nothing of its own.
app.MapGet("/players/{id:guid}", async (Guid id, LeveeClient platform, CancellationToken ct) =>
    await platform.SendAsync(new GetPlayer(id), ct) is { IsSuccess: true } player ? Results.Text(player.Value.Name) : Results.NotFound());
// end-snippet

app.Run();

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
