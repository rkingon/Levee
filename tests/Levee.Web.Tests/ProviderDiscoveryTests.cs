using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Levee.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// The web's sessions kept by Levee.Identity, found where its discovery names them, wherever the provider put them and under
/// whatever it's mounted at: never beside its token endpoint by guesswork.
/// </summary>
public sealed class ProviderDiscoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<string> _asked = [];

    private sealed class Provider(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }

    private async Task<IWebSessionStore> StoreAsync(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://site.test/auth/",
            ["Identity:ClientId"] = "web",
            ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.Backchannel = new HttpClient(new Provider(request =>
        {
            _asked.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(answer(request));
        })));
        builder.Services.AddAuthorization();
        var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapLeveeSignIn();
        await web.StartAsync(Ct);
        return web.Services.GetRequiredService<IWebSessionStore>();
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private const string Discovered = """
        {"issuer":"https://site.test/auth/","authorization_endpoint":"https://site.test/auth/oauth/authorize","token_endpoint":"https://site.test/auth/oauth/token",
         "jwks_uri":"https://site.test/auth/.well-known/jwks","levee_web_session_endpoint":"https://site.test/auth/sessions/read",
         "levee_web_session_write_endpoint":"https://site.test/auth/sessions/write"}
        """;

    [Fact]
    public async Task A_session_is_read_where_the_providers_discovery_names_it()
    {
        var store = await StoreAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/auth/.well-known/openid-configuration" => Json(Discovered),
            "/auth/.well-known/jwks" => Json("""{"keys":[]}"""),
            _ => Json("""{"record":null}"""),
        });

        Assert.Null(await store.ReadAsync("key", Ct));
        Assert.Equal(["POST https://site.test/auth/sessions/read"], _asked.Where(a => a.StartsWith("POST", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_provider_whose_discovery_names_no_sessions_keeps_none_for_the_web()
    {
        var store = await StoreAsync(request => request.RequestUri!.AbsolutePath == "/auth/k"
            ? Json("""{"keys":[]}""")
            : Json("""{"issuer":"https://site.test/auth/","authorization_endpoint":"https://site.test/auth/a","token_endpoint":"https://site.test/auth/t","jwks_uri":"https://site.test/auth/k"}"""));

        var refused = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => store.ReadAsync("key", Ct));

        Assert.Contains("keeps no sessions for it", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_out_of_reach_is_a_failure_to_try_again_not_one_that_keeps_no_sessions()
    {
        var store = await StoreAsync(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));

        await Assert.ThrowsAsync<HttpRequestException>(() => store.ReadAsync("key", Ct));
    }
}
