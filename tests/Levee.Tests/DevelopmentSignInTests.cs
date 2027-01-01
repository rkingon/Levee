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

[Operation("probe.me", "member", Unscoped = true, Summary = "Who the caller is, in no tenant.")]
public sealed record Myself : IOperation<Caller>;

[Operation("probe.hello", "anyone", Unscoped = true, Summary = "Who the caller is, signed in or not.")]
public sealed record Hello : IOperation<Caller>;

public sealed record Caller(string Subject);

internal sealed class WhoAmIHandler : IOperationHandler<WhoAmI, Caller>
{
    public Task<Result<Caller>> HandleAsync(WhoAmI operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Caller>>(new Caller(context.Principal.Subject));
}

internal sealed class MeHandler : IOperationHandler<Myself, Caller>
{
    public Task<Result<Caller>> HandleAsync(Myself operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Caller>>(new Caller(context.Principal.Subject));
}

internal sealed class HelloHandler : IOperationHandler<Hello, Caller>
{
    public Task<Result<Caller>> HandleAsync(Hello operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Caller>>(new Caller(context.Principal.Subject));
}

/// <summary>As the scaffold's: anyone in no one's scope, a member in their own tenant (none, for an app with no tenants).</summary>
[Refuses("access.unknown")]
internal sealed class SignedInAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            ("member", Member member) when request.Scope is { Platform: false } && request.Scope.Key == member.Tenant => null,
            var (access, _) => Error.Forbidden("access.unknown", $"Nothing grants '{access}' here."),
        });
}

/// <summary>As a scaffolded web writes it: the token the user's sign-in saved goes with each platform call, when they have one.</summary>
internal sealed class ForwardSavedToken(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync("access_token") is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Development's sign-in, end to end: a web signs its user in by the fields the app names (no password) and forwards the
/// token its cookie holds; the Host's Development authentication makes each field a claim, and the Host's own mapping (the
/// delegate MapLeveeOperations takes, as it would read the identity provider's token) makes the caller. The shape is the
/// app's: a subject and a tenant as the scaffold writes it, an org and a workspace, or no tenant at all. A caller who
/// didn't sign in is sent as no one, with or without a sign-in registered. Neither starts outside Development.
/// </summary>
public sealed class DevelopmentSignInTests : IAsyncDisposable
{
    private static readonly DevelopmentSignInField[] Scaffold = [new("sub", "Subject", "ada"), new("tenant", "Tenant", "acme")];

    private readonly List<WebApplication> _apps = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>As the scaffold's Authentication.Principal: a member of the token's tenant.</summary>
    private static Principal? SubjectAndTenant(HttpContext http) => http.User.Identity?.IsAuthenticated != true ? new AnonymousPrincipal()
        : http.User.FindFirstValue("sub") is { } subject && http.User.FindFirstValue("tenant") is { } tenant ? new Member(subject, tenant) : null;

    private async Task<WebApplication> HostAsync(Func<HttpContext, Principal?> principal, string environment = "Development", bool signIn = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, SignedInAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        var authentication = builder.Services.AddAuthentication();
        if (signIn)
        {
            authentication.AddLeveeDevelopment();
        }
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.MapLeveeOperations(principal);
        await app.StartAsync(Ct);
        return app;
    }

    private async Task<WebApplication> WebAsync(WebApplication host, DevelopmentSignInField[]? fields, string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        var authentication = builder.Services.AddAuthentication();
        if (fields is not null)
        {
            builder.Services.AddAppSignIn();
            authentication.AddLeveeDevelopmentSignIn(fields);
        }
        builder.Services.AddLeveeClient(LeveeComposition.Catalog, http => http.BaseAddress = new Uri("http://platform"))
            .AddHttpMessageHandler<ForwardSavedToken>()
            .ConfigurePrimaryHttpMessageHandler(() => host.GetTestServer().CreateHandler());
        builder.Services.AddTransient<ForwardSavedToken>().AddHttpContextAccessor();
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        if (fields is not null)
        {
            app.MapLeveeDevelopmentSignIn();
        }
        app.MapGet("/whoami/{tenant}", async (string tenant, LeveeClient client, CancellationToken ct) => Answer(await client.SendAsync(new WhoAmI(tenant), ct)));
        app.MapGet("/me", async (LeveeClient client, CancellationToken ct) => Answer(await client.SendAsync(new Myself(), ct)));
        app.MapGet("/hello", async (LeveeClient client, CancellationToken ct) => Answer(await client.SendAsync(new Hello(), ct)));
        await app.StartAsync(Ct);
        return app;
    }

    private static IResult Answer(Result<Caller> answer) => answer.IsSuccess ? Results.Text(answer.Value.Subject)
        : Results.Text(answer.Error.Code + " " + answer.Error.Message, statusCode: StatusCodes.Status403Forbidden);

    private static async Task<string> SignInAsync(HttpClient web, params KeyValuePair<string, string>[] values)
    {
        var form = await web.GetStringAsync("/sign-in", Ct);
        foreach (var (name, _) in values)
        {
            Assert.Contains($"name=\"{name}\"", form, StringComparison.Ordinal);
        }
        using var signIn = await web.PostAsync("/sign-in", new FormUrlEncodedContent([.. values, new("returnUrl", "/me")]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.Equal("/me", signIn.Headers.Location?.OriginalString);
        var cookie = signIn.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? string.Join("; ", cookies.Select(c => c.Split(';')[0]).Where(c => c.StartsWith(".Levee.DevelopmentSignIn", StringComparison.Ordinal)))
            : "";
        Assert.False(string.IsNullOrEmpty(cookie));
        return cookie;
    }

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient web, string path, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        using var response = await web.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Signed_in_as_the_scaffold_asks_a_member_calls_their_tenants_operation_and_no_other()
    {
        var web = (await WebAsync(await HostAsync(SubjectAndTenant), Scaffold)).GetTestClient();

        var cookie = await SignInAsync(web, new("sub", "ada"), new("tenant", "acme"));

        Assert.Equal((HttpStatusCode.OK, "ada"), await GetAsync(web, "/whoami/acme", cookie));
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(web, "/whoami/globex", cookie)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(web, "/whoami/acme")).Status);
        Assert.Equal((HttpStatusCode.OK, "ada"), await GetAsync(web, "/hello", cookie));
    }

    [Fact]
    public async Task An_app_whose_callers_are_an_orgs_workspace_members_names_its_own_fields_and_maps_them_itself()
    {
        var host = await HostAsync(http => http.User.Identity?.IsAuthenticated != true ? new AnonymousPrincipal()
            : http.User.FindFirstValue("user") is { } user && http.User.FindFirstValue("org") is { } org && http.User.FindFirstValue("workspace") is { } workspace
                ? new Member(user, $"{org}:{workspace}") : null);
        var web = (await WebAsync(host, [new("user", "User"), new("org", "Organization"), new("workspace", "Workspace")])).GetTestClient();

        var form = await web.GetStringAsync("/sign-in", Ct);
        var cookie = await SignInAsync(web, new("user", "u_7"), new("org", "acme"), new("workspace", "design"));

        Assert.Contains(">Organization</label>", form, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant", form, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("name=\"sub\"", form, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, "u_7"), await GetAsync(web, "/whoami/acme:design", cookie));
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(web, "/whoami/acme:ops", cookie)).Status);
        Assert.Contains("Signed in as u_7, Organization acme, Workspace design.", await GetStringAsync(web, "/sign-in", cookie), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_with_no_tenants_signs_in_a_subject_alone()
    {
        var host = await HostAsync(http => http.User.Identity?.IsAuthenticated != true ? new AnonymousPrincipal()
            : http.User.FindFirstValue("sub") is { } subject ? new Member(subject, null) : null);
        var web = (await WebAsync(host, [new("sub", "Subject")])).GetTestClient();

        var cookie = await SignInAsync(web, [new("sub", "ada")]);

        Assert.Equal((HttpStatusCode.OK, "ada"), await GetAsync(web, "/me", cookie));
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(web, "/whoami/acme", cookie)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(web, "/me")).Status);
    }

    [Fact]
    public async Task A_caller_who_didnt_sign_in_calls_what_anyone_may_as_no_one()
    {
        var web = (await WebAsync(await HostAsync(SubjectAndTenant), Scaffold)).GetTestClient();

        Assert.Equal((HttpStatusCode.OK, "anonymous"), await GetAsync(web, "/hello"));
    }

    [Fact]
    public async Task Published_with_no_identity_provider_yet_an_anonymous_call_goes_through_carrying_no_credential()
    {
        // The trial's: a web and Host outside Development, with authentication and no scheme at all, where asking for the
        // saved token throws.
        var host = await HostAsync(SubjectAndTenant, "Production", signIn: false);
        var web = (await WebAsync(host, fields: null, "Production")).GetTestClient();

        Assert.Equal((HttpStatusCode.OK, "anonymous"), await GetAsync(web, "/hello"));
        Assert.StartsWith("access.unknown ", (await GetAsync(web, "/whoami/acme")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("/\t/evil.example/")]
    public async Task A_sign_in_with_nothing_given_is_the_form_again_and_a_return_elsewhere_goes_home(string elsewhere)
    {
        var web = (await WebAsync(await HostAsync(SubjectAndTenant), Scaffold)).GetTestClient();

        using var nobody = await web.PostAsync("/sign-in", new FormUrlEncodedContent([new("sub", " "), new("tenant", ""), new("returnUrl", elsewhere)]), Ct);
        using var away = await web.PostAsync("/sign-in",
            new FormUrlEncodedContent([new("sub", "ada"), new("tenant", "acme"), new("returnUrl", elsewhere)]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, nobody.StatusCode);
        var form = await nobody.Content.ReadAsStringAsync(Ct);
        Assert.Contains("role=\"alert\"", form, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/\"", form, StringComparison.Ordinal);
        Assert.Equal("/", away.Headers.Location?.OriginalString);
    }

    [Fact]
    public void A_field_is_named_as_a_claim_and_a_sign_in_asks_for_at_least_one_each_named_once()
    {
        var authentication = new ServiceCollection().AddAuthentication();

        var none = Assert.Throws<ArgumentException>(() => authentication.AddLeveeDevelopmentSignIn());
        var twice = Assert.Throws<ArgumentException>(() => authentication.AddLeveeDevelopmentSignIn(new("sub"), new("sub", "Again")));
        var reserved = Assert.Throws<ArgumentException>(() => new DevelopmentSignInField("returnUrl"));
        var spaced = Assert.Throws<ArgumentException>(() => new DevelopmentSignInField("org id"));

        Assert.Contains("Fix: name what the Host reads", none.Message, StringComparison.Ordinal);
        Assert.Contains("'sub' is named twice", twice.Message, StringComparison.Ordinal);
        Assert.Contains("never returnUrl", reserved.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", spaced.Message, StringComparison.Ordinal);
        Assert.Equal(("org_id", "org_id"), (new DevelopmentSignInField("org_id").Name, new DevelopmentSignInField("org_id").Label));
    }

    [Fact]
    public async Task Its_endpoints_mapped_with_no_sign_in_registered_refuse_with_the_fix()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        var refused = Assert.Throws<InvalidOperationException>(() => app.MapLeveeDevelopmentSignIn());

        Assert.Contains("Fix: register it behind builder.Environment.IsDevelopment()", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_token_carries_the_apps_values_in_order_and_nothing_else_reads_as_one()
    {
        var token = DevelopmentToken.Make([new("user", "u_7"), new("org", "acme"), new("workspace", "design")]);

        Assert.StartsWith("levee-dev.", token, StringComparison.Ordinal);
        Assert.Equal([new("user", "u_7"), new("org", "acme"), new("workspace", "design")], DevelopmentToken.Read(token));
        Assert.Equal([new KeyValuePair<string, string>("sub", "ada")], DevelopmentToken.Read(DevelopmentToken.Make([new("sub", "ada")])));
        Assert.Null(DevelopmentToken.Read("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhZGEifQ.sig"));
        Assert.Null(DevelopmentToken.Read("levee-dev.not base64"));
        Assert.Null(DevelopmentToken.Read(Dev("{}")));
        Assert.Null(DevelopmentToken.Read(Dev("""{"sub":"ada","admin":true}""")));
        Assert.Null(DevelopmentToken.Read(Dev("""{"sub":"ada","sub":"bob"}""")));
        Assert.Null(DevelopmentToken.Read(Dev("""{"sub":" "}""")));
        Assert.Null(DevelopmentToken.Read(Dev("""["ada"]""")));
        Assert.Throws<ArgumentException>(() => DevelopmentToken.Make([]));

        static string Dev(string json) => "levee-dev." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Sandbox")]
    public async Task Neither_the_Host_nor_a_web_starts_outside_Development_with_it(string environment)
    {
        var host = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(SubjectAndTenant, environment));
        var web = await Assert.ThrowsAsync<InvalidOperationException>(async () => await WebAsync(await HostAsync(SubjectAndTenant), Scaffold, environment));

        Assert.StartsWith($"The Host's Development authentication (AddLeveeDevelopment) is registered in {environment}, outside Development", host.Message, StringComparison.Ordinal);
        Assert.StartsWith($"The web's Development sign-in (AddLeveeDevelopmentSignIn) is registered in {environment}, outside Development", web.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: register it only where builder.Environment.IsDevelopment()", web.Message, StringComparison.Ordinal);
    }

    private static async Task<string> GetStringAsync(HttpClient web, string path, string cookie)
    {
        var (status, body) = await GetAsync(web, path, cookie);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }
}
