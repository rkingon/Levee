using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Tests;

[Operation("probe.whoami", "member", Summary = "Who the caller is, in their tenant.")]
public sealed record WhoAmI(string Tenant) : IOperation<Caller>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record Caller(string Subject);

internal sealed class WhoAmIHandler : IOperationHandler<WhoAmI, Caller>
{
    public Task<Result<Caller>> HandleAsync(WhoAmI operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Caller>>(new Caller(context.Principal.Subject));
}

/// <summary>As a scaffolded web writes it: the token the user's sign-in saved goes with each platform call.</summary>
internal sealed class ForwardSavedToken(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } http && await http.GetTokenAsync("access_token") is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Development's sign-in, end to end: a web signs its user in (a subject and a tenant, no password) and forwards the token
/// its cookie holds; the Host's Development authentication makes the caller from it, and a member's operation runs as them,
/// in their tenant only. Neither starts outside Development.
/// </summary>
public sealed class DevelopmentSignInTests : IAsyncDisposable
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

    private async Task<WebApplication> HostAsync(string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        builder.Services.AddAuthentication().AddLeveeDevelopment();
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.MapLeveeOperations(http => http.User.Identity?.IsAuthenticated != true ? new AnonymousPrincipal()
            : http.User.FindFirstValue("sub") is { } subject ? new Member(subject, http.User.FindFirstValue("tenant")) : null);
        await app.StartAsync(Ct);
        return app;
    }

    private async Task<WebApplication> WebAsync(WebApplication host, string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn();
        builder.Services.AddLeveeClient(LeveeComposition.Catalog, http => http.BaseAddress = new Uri("http://platform"))
            .AddHttpMessageHandler<ForwardSavedToken>()
            .ConfigurePrimaryHttpMessageHandler(() => host.GetTestServer().CreateHandler());
        builder.Services.AddTransient<ForwardSavedToken>().AddHttpContextAccessor();
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.MapLeveeDevelopmentSignIn();
        app.MapGet("/whoami/{tenant}", async (string tenant, LeveeClient client, CancellationToken ct) =>
            await client.SendAsync(new WhoAmI(tenant), ct) is var answer && answer.IsSuccess ? Results.Text(answer.Value.Subject)
                : Results.Text(answer.Error.Code + " " + answer.Error.Message, statusCode: StatusCodes.Status403Forbidden));
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<string?> SignInAsync(HttpClient web, string subject, string tenant)
    {
        var form = await web.GetStringAsync("/_levee/sign-in", Ct);
        Assert.Contains("name=\"subject\"", form, StringComparison.Ordinal);
        using var signIn = await web.PostAsync("/_levee/sign-in",
            new FormUrlEncodedContent([new("subject", subject), new("tenant", tenant), new("returnUrl", "/whoami/acme")]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.Equal("/whoami/acme", signIn.Headers.Location?.OriginalString);
        return signIn.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? string.Join("; ", cookies.Select(c => c.Split(';')[0]).Where(c => c.StartsWith(".Levee.DevelopmentSignIn", StringComparison.Ordinal)))
            : null;
    }

    [Fact]
    public async Task A_web_signed_in_for_development_calls_a_members_operation_as_them_in_their_tenant_only()
    {
        var host = await HostAsync();
        var web = (await WebAsync(host)).GetTestClient();

        var cookie = await SignInAsync(web, "ada", "acme");
        Assert.False(string.IsNullOrEmpty(cookie));
        using var mine = new HttpRequestMessage(HttpMethod.Get, "/whoami/acme") { Headers = { { "Cookie", cookie } } };
        using var theirs = new HttpRequestMessage(HttpMethod.Get, "/whoami/globex") { Headers = { { "Cookie", cookie } } };
        using var answered = await web.SendAsync(mine, Ct);
        using var refused = await web.SendAsync(theirs, Ct);
        using var anonymous = await web.GetAsync("/whoami/acme", Ct);

        Assert.True(answered.StatusCode == HttpStatusCode.OK, await answered.Content.ReadAsStringAsync(Ct));
        Assert.Equal("ada", await answered.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
    }

    [Fact]
    public async Task A_sign_in_with_no_subject_is_the_form_again_and_a_return_elsewhere_goes_home()
    {
        var web = (await WebAsync(await HostAsync())).GetTestClient();

        using var nobody = await web.PostAsync("/_levee/sign-in", new FormUrlEncodedContent([new("subject", " "), new("tenant", "acme")]), Ct);
        using var away = await web.PostAsync("/_levee/sign-in",
            new FormUrlEncodedContent([new("subject", "ada"), new("tenant", "acme"), new("returnUrl", "//evil.example/")]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, nobody.StatusCode);
        Assert.Contains("role=\"alert\"", await nobody.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("/", away.Headers.Location?.OriginalString);
    }

    [Fact]
    public void The_token_names_its_subject_and_tenant_and_nothing_else_reads_as_one()
    {
        var token = DevelopmentCredential.Make("ada", "acme");

        Assert.StartsWith("levee-dev.", token, StringComparison.Ordinal);
        Assert.Equal(("ada", "acme"), DevelopmentCredential.Read(token));
        Assert.Equal(("ada", (string?)null), DevelopmentCredential.Read(DevelopmentCredential.Make("ada", null)));
        Assert.Null(DevelopmentCredential.Read("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhZGEifQ.sig"));
        Assert.Null(DevelopmentCredential.Read("levee-dev.not base64"));
        Assert.Null(DevelopmentCredential.Read("levee-dev." + Convert.ToBase64String("{\"tenant\":\"acme\"}"u8.ToArray()).TrimEnd('=')));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Neither_the_Host_nor_a_web_starts_outside_Development_with_it(string environment)
    {
        var host = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(environment));
        var web = await Assert.ThrowsAsync<InvalidOperationException>(async () => await WebAsync(await HostAsync(), environment));

        Assert.StartsWith($"The Host's Development authentication (AddLeveeDevelopment) is registered in {environment}, outside Development", host.Message, StringComparison.Ordinal);
        Assert.StartsWith($"The web's Development sign-in (AddLeveeDevelopmentSignIn) is registered in {environment}, outside Development", web.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: register it only where builder.Environment.IsDevelopment()", web.Message, StringComparison.Ordinal);
    }
}
