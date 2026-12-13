using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Examples.Host;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Examples.Tests;

public sealed class RetiringSignOnTests
{
    private const string Issuer = "https://login.acme.example/";

    private static OpenIdConnectOptions Options(AcmeLogin? provider = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RetiringSignOn:Acme:Issuer"] = Issuer,
            ["RetiringSignOn:Acme:ClientId"] = "levee-app",
        });
        builder.AddTenantsSignOnRetiringItsRuntimeScheme();
        if (provider is not null)
        {
            builder.Services.Configure<OpenIdConnectOptions>("acme-sso", o => o.BackchannelHttpHandler = provider);
        }
        using var services = builder.Services.BuildServiceProvider();
        return services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("acme-sso");
    }

    [Fact]
    public void The_scheme_0_13_1_added_as_it_ran_takes_a_token_of_the_issuer_its_logins_were_made_at_alone()
    {
        var parameters = Options().TokenValidationParameters;

        string Validated(string issuer) => parameters.IssuerValidator!(issuer, null!, parameters);

        Assert.Equal(Issuer, Validated(Issuer));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://login.acme.example"));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://LOGIN.acme.example/"));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://elsewhere.example/"));
    }

    [Theory]
    [InlineData("https://elsewhere.example/", null, "https://elsewhere.example/")]
    [InlineData("https://login.acme.example", null, "https://login.acme.example")]
    // IdentityModel would take the last, this issuer.
    [InlineData("https://elsewhere.example/", Issuer, "ambiguously")]
    public async Task Its_providers_discovery_naming_another_issuer_is_refused_before_any_endpoint_it_names_is_reached(string named, string? alsoNamed, string told)
    {
        var provider = new AcmeLogin(named, alsoNamed);

        var refused = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            Options(provider).ConfigurationManager!.GetConfigurationAsync(TestContext.Current.CancellationToken));

        Assert.Contains($"names the issuer {told}, not {Issuer}", refused.ToString(), StringComparison.Ordinal);
        Assert.Equal([Issuer + ".well-known/openid-configuration"], provider.Reached.Distinct());
    }

    [Fact]
    public async Task Its_providers_discovery_naming_its_issuer_is_read_once_with_its_keys()
    {
        var provider = new AcmeLogin(Issuer);

        var configuration = await Options(provider).ConfigurationManager!.GetConfigurationAsync(TestContext.Current.CancellationToken);

        Assert.Equal((Issuer, "https://tokens.acme.example/token"), (configuration.Issuer, configuration.TokenEndpoint));
        Assert.Single(configuration.SigningKeys);
        Assert.Equal([Issuer + ".well-known/openid-configuration", "https://keys.acme.example/jwks"], provider.Reached);
    }

    /// <summary>
    /// The provider's discovery naming <paramref name="issuer"/> (and <paramref name="alsoNamed"/> after it, as <c>Issuer</c>),
    /// its keys and token endpoint on hosts of their own.
    /// </summary>
    private sealed class AcmeLogin(string issuer, string? alsoNamed = null) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Reached { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Reached.Enqueue(url);
            var discovery = new Dictionary<string, object>
            {
                ["issuer"] = issuer,
                ["authorization_endpoint"] = Issuer + "authorize",
                ["token_endpoint"] = "https://tokens.acme.example/token",
                ["jwks_uri"] = "https://keys.acme.example/jwks",
            };
            if (alsoNamed is not null)
            {
                discovery["Issuer"] = alsoNamed;
            }
            object? body = url switch
            {
                Issuer + ".well-known/openid-configuration" => discovery,
                "https://keys.acme.example/jwks" => new
                {
                    keys = new[] { new { kty = "RSA", use = "sig", kid = "k1", alg = "RS256", n = Base64UrlEncoder.Encode(new byte[256]), e = "AQAB" } },
                },
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }
}
