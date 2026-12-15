using System.Security.Claims;
using Levee.Client;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A form's key through a whole web (MapLeveeWeb), in front of a platform that refuses a key from no one as the dispatcher
/// does: a signed-out visitor's post goes with no key at all, its form's or the client's, and is written, a key posted that
/// isn't one too, since nothing takes it.
/// </summary>
public sealed partial class FormKeyTests
{
    [Theory]
    [InlineData(null, "form-1", null)]
    [InlineData(null, "not a key", null)]
    [InlineData("ada", "form-1", "form-1")]
    // Signed in by an identity that isn't the principal's first, as a sign-in's second scheme makes it.
    [InlineData("ada behind", "form-1", "form-1")]
    public async Task Through_a_web_a_forms_write_goes_under_its_key_only_for_a_visitor_signed_in(string? visitor, string sent, string? key)
    {
        var platform = new FakePlatform(request => request.Headers.Contains("Idempotency-Key") && request.Headers.Authorization is null
            ? FakePlatform.Refused(Error.Validation(LeveeErrors.InvalidIdempotencyKey, "A key is held by a caller who signs in."))
            : FakePlatform.Json("{}"));
        await using var web = await WholeWebAsync(platform);
        var client = web.GetTestClient();
        using var tokens = new HttpRequestMessage(HttpMethod.Get, "/token");
        Visit(tokens, visitor);
        using var issued = await client.SendAsync(tokens, Ct);

        using var post = Post("/acme/keyed", visitor, ("text", "Ship it"), ("idempotency-key", sent));
        post.Headers.Add("RequestVerificationToken", await issued.Content.ReadAsStringAsync(Ct));
        post.Headers.Add("Cookie", string.Join("; ", issued.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        using var posted = await client.SendAsync(post, Ct);

        Assert.Equal(200, (int)posted.StatusCode);
        Assert.Equal([key], platform.Sent.Select(r => r.Headers.TryGetValues("Idempotency-Key", out var sent) ? sent.Single() : null));
    }

    private static void Visit(HttpRequestMessage request, string? visitor)
    {
        if (visitor is not null)
        {
            request.Headers.Add("X-Visitor", visitor);
        }
    }

    private static async Task<WebApplication> WholeWebAsync(FakePlatform platform)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests", EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o => o.RunVite = false);
        builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri("http://platform"))
            .AddHttpMessageHandler<ForwardVisitor>()
            .ConfigurePrimaryHttpMessageHandler(() => platform);
        builder.Services.AddTransient<ForwardVisitor>();
        var web = builder.Build();
        // The app's sign-in, standing in: the visitor the header names.
        web.Use((http, next) =>
        {
            if (http.Request.Headers["X-Visitor"] is [{ } visitor])
            {
                var signedIn = new ClaimsIdentity([new Claim("sub", visitor.Split(' ')[0])], "test");
                http.User = visitor.EndsWith(" behind", StringComparison.Ordinal)
                    ? new ClaimsPrincipal([new ClaimsIdentity(), signedIn])
                    : new ClaimsPrincipal(signedIn);
            }
            return next(http);
        });
        web.MapGet("/token", (HttpContext http, IAntiforgery antiforgery) => antiforgery.GetAndStoreTokens(http).RequestToken);
        web.MapLeveeWeb<AssetsApp>();
        await web.StartAsync(Ct);
        return web;
    }

    /// <summary>As a web's handler forwarding its sign-in: the signed-in visitor, as the platform reads them; no one, nothing.</summary>
    private sealed class ForwardVisitor(IHttpContextAccessor accessor) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (accessor.HttpContext?.User.FindFirst("sub")?.Value is { } visitor)
            {
                request.Headers.Authorization = new("Bearer", visitor);
            }
            return base.SendAsync(request, cancellationToken);
        }
    }
}
