using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

[Operation("probe.sign_guestbook", "anyone", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.None,
    Summary = "Signs the guestbook, signed in or not.")]
public sealed record SignGuestbook(string Name) : IOperation<Caller>;

internal sealed class SignGuestbookHandler : IOperationHandler<SignGuestbook, Caller>
{
    public static ConcurrentDictionary<string, int> Signed { get; } = new();

    public Task<Result<Caller>> HandleAsync(SignGuestbook operation, OperationContext context, CancellationToken ct)
    {
        Signed.AddOrUpdate(operation.Name, 1, (_, n) => n + 1);
        return Task.FromResult<Result<Caller>>(new Caller(context.Principal.Subject));
    }
}

/// <summary>
/// A web (Levee.Web) whose <c>LeveeClient</c> keeps idempotency keys on, in front of the platform's own dispatcher: a key is
/// held only by a caller who signs in, so a signed-out visitor's write goes with none, once, and a signed-in one's with its key.
/// </summary>
public sealed class WebAnonymousWriteTests : IAsyncDisposable
{
    private readonly List<WebApplication> _apps = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_signed_out_visitors_write_goes_with_no_key_and_is_written()
    {
        var (web, sent) = await WebAsync();
        var name = $"n{Guid.NewGuid():N}";

        var (status, body) = await PostAsync(web, name);

        Assert.Equal((HttpStatusCode.OK, "anonymous"), (status, body));
        Assert.Equal([null], sent.Keys);
        Assert.Equal(1, SignGuestbookHandler.Signed[name]);
    }

    [Fact]
    public async Task A_signed_in_callers_write_through_the_same_web_carries_its_key()
    {
        var (web, sent) = await WebAsync();
        var name = $"n{Guid.NewGuid():N}";

        var (status, body) = await PostAsync(web, name, await SignInAsync(web, "ada"));

        Assert.Equal((HttpStatusCode.OK, "ada"), (status, body));
        Assert.NotNull(Assert.Single(sent.Keys));
    }

    [Theory]
    [InlineData(null, "anonymous", null)]
    [InlineData("ada", "ada", "the-callers-key")]
    public async Task A_key_the_web_gives_its_write_goes_only_for_a_visitor_signed_in(string? signedIn, string subject, string? key)
    {
        var (web, sent) = await WebAsync();
        var name = $"n{Guid.NewGuid():N}";

        var (status, body) = await PostAsync(web, $"{name}/keyed", signedIn is null ? null : await SignInAsync(web, signedIn));

        Assert.Equal((HttpStatusCode.OK, subject), (status, body));
        Assert.Equal([key], sent.Keys);
        Assert.Equal(1, SignGuestbookHandler.Signed[name]);
    }

    [Fact]
    public async Task A_signed_out_visitors_write_whose_answer_was_lost_isnt_sent_again()
    {
        var (web, sent) = await WebAsync(loseFirstAnswer: true);
        var name = $"n{Guid.NewGuid():N}";

        var (status, body) = await PostAsync(web, name);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.StartsWith(LeveeErrors.Unreachable, body, StringComparison.Ordinal);
        Assert.Equal([null], sent.Keys);
        Assert.Equal(1, SignGuestbookHandler.Signed[name]);
    }

    [Fact]
    public async Task A_signed_in_callers_write_whose_answer_was_lost_is_sent_again_under_its_key_and_written_once()
    {
        var (web, sent) = await WebAsync(loseFirstAnswer: true);
        var name = $"n{Guid.NewGuid():N}";

        var (status, body) = await PostAsync(web, name, await SignInAsync(web, "ada"));

        Assert.Equal((HttpStatusCode.OK, "ada"), (status, body));
        Assert.Equal(2, sent.Keys.Count);
        Assert.NotNull(sent.Keys[0]);
        Assert.Equal(sent.Keys[0], sent.Keys[1]);
        Assert.Equal(1, SignGuestbookHandler.Signed[name]);
    }

    [Fact]
    public async Task A_write_a_signed_in_request_left_running_goes_with_no_key_once_the_request_has_ended()
    {
        var (web, sent) = await WebAsync();
        var name = $"n{Guid.NewGuid():N}";

        var (status, _) = await PostAsync(web, $"{name}/later", await SignInAsync(web, "ada"));
        _release.SetResult();
        var later = await _later.Task.WaitAsync(Ct);

        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Equal("anonymous", later.Value.Subject);
        Assert.Equal([null], sent.Keys);
        Assert.Equal(1, SignGuestbookHandler.Signed[name]);
    }

    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource<Result<Caller>> _later = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task<(HttpClient Web, Sent Sent)> WebAsync(bool loseFirstAnswer = false)
    {
        var platform = WebApplication.CreateBuilder();
        platform.WebHost.UseTestServer();
        platform.Configuration["Probe:Greeter"] = "en";
        platform.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, SignedInAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(platform.Configuration);
        var host = platform.Build();
        _apps.Add(host);
        host.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() is { Length: > 7 } bearer
            ? new Member(bearer["Bearer ".Length..], null) : new AnonymousPrincipal());
        await host.StartAsync(Ct);

        var sent = new Sent(loseFirstAnswer);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o => o.RunVite = false);
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddLeveeClient(LeveeComposition.Catalog, http => http.BaseAddress = new Uri("http://platform"),
                options => options.RetryDelay = TimeSpan.Zero)
            .AddHttpMessageHandler<ForwardSubject>()
            .AddHttpMessageHandler(() => sent)
            .ConfigurePrimaryHttpMessageHandler(() => host.GetTestServer().CreateHandler());
        builder.Services.AddTransient<ForwardSubject>();
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.MapGet("/sign-in/{subject}", async (string subject, HttpContext http) =>
        {
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.NoContent();
        });
        app.MapPost("/guestbook/{name}", async (string name, LeveeClient platform, CancellationToken ct) =>
            {
                var signed = await platform.SendAsync(new SignGuestbook(name), ct);
                return signed.IsSuccess ? Results.Text(signed.Value.Subject)
                    : Results.Text(signed.Error.Code + " " + signed.Error.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            })
            .DisableAntiforgery();
        app.MapPost("/guestbook/{name}/keyed", async (string name, LeveeClient platform, CancellationToken ct) =>
            {
                var signed = await platform.SendAsync(new SignGuestbook(name), "the-callers-key", ct);
                return signed.IsSuccess ? Results.Text(signed.Value.Subject) : Results.Text(signed.Error.Code, statusCode: StatusCodes.Status503ServiceUnavailable);
            })
            .DisableAntiforgery();
        app.MapPost("/guestbook/{name}/later", (string name, LeveeClient platform, IHttpContextAccessor accessor) =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _release.Task;
                        // The request's context gone, as its forwarding handler then finds it.
                        while (accessor.HttpContext is not null)
                        {
                            await Task.Delay(10);
                        }
                        _later.SetResult(await platform.SendAsync(new SignGuestbook(name), CancellationToken.None));
                    }
                    catch (Exception e)
                    {
                        _later.SetException(e);
                    }
                });
                return Results.Accepted();
            })
            .DisableAntiforgery();
        app.MapLeveeWeb<GuestbookApp>();
        await app.StartAsync(Ct);
        return (app.GetTestClient(), sent);
    }

    private static async Task<string> SignInAsync(HttpClient web, string subject)
    {
        using var response = await web.GetAsync($"/sign-in/{subject}", Ct);
        return string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(HttpClient web, string name, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/guestbook/{name}");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        using var response = await web.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>As a web's handler forwarding its sign-in: the signed-in subject, as the platform reads it; no one, nothing.</summary>
    private sealed class ForwardSubject(IHttpContextAccessor accessor) : DelegatingHandler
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

    /// <summary>The key each send carried; and, asked to, the first answer lost on the way back after the platform did the work.</summary>
    private sealed class Sent(bool loseFirstAnswer) : DelegatingHandler
    {
        public List<string?> Keys { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null);
            var answer = await base.SendAsync(request, cancellationToken);
            if (!loseFirstAnswer || Keys.Count > 1)
            {
                return answer;
            }
            answer.Dispose();
            return new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>bad gateway</html>") };
        }
    }
}

public sealed class GuestbookApp : ComponentBase;
