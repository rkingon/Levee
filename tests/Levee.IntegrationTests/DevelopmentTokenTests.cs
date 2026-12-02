using System.Net.Http.Headers;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>A test's Development token signs in at a Host as a web's Development sign-in does: each value a claim of its name.</summary>
public sealed class DevelopmentTokenTests
{
    [Fact]
    public async Task A_tests_token_is_the_caller_at_the_Hosts_Development_authentication()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication().AddLeveeDevelopment();
        await using var host = builder.Build();
        host.UseAuthentication();
        host.MapGet("/who", (HttpContext http) => $"{http.User.Identity?.Name}/{http.User.FindFirstValue("tenant")}");
        await host.StartAsync(ct);
        using var http = host.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme")));

        Assert.Equal("ada/acme", await http.GetStringAsync("/who", ct));
    }

    [Fact]
    public void A_token_names_each_claim_once_with_a_value()
    {
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For());
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For(("sub", "ada"), ("sub", "bob")));
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For(("sub", " ")));
    }
}
