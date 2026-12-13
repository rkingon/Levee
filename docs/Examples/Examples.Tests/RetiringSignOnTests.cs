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
    [Fact]
    public void The_scheme_0_13_1_added_as_it_ran_takes_a_token_of_the_issuer_its_logins_were_made_at_alone()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RetiringSignOn:Acme:Issuer"] = "https://login.acme.example/",
            ["RetiringSignOn:Acme:ClientId"] = "levee-app",
        });
        builder.AddTenantsSignOnRetiringItsRuntimeScheme();
        using var services = builder.Services.BuildServiceProvider();
        var parameters = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("acme-sso").TokenValidationParameters;

        string Validated(string issuer) => parameters.IssuerValidator!(issuer, null!, parameters);

        Assert.Equal("https://login.acme.example/", Validated("https://login.acme.example/"));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://login.acme.example"));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://LOGIN.acme.example/"));
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => Validated("https://elsewhere.example/"));
    }
}
