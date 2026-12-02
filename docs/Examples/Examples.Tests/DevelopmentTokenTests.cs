using Levee.AspNetCore;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

public sealed class DevelopmentTokenTests
{
    [Fact]
    public async Task A_caller_with_no_web_signs_in_with_a_Development_token()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication().AddLeveeDevelopment();
        await using var host = builder.Build();
        host.UseAuthentication();
        host.MapGet("/who", (HttpContext request) => request.User.Identity?.Name);
        await host.StartAsync(ct);

        // begin-snippet: development-token
        using var http = host.GetTestClient();
        // Signed in as a web's Development sign-in signs in: each value a claim the Host's principal is made from.
        http.DefaultRequestHeaders.Authorization = new("Bearer", LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme")));
        // end-snippet

        Assert.Equal("ada", await http.GetStringAsync("/who", ct));
    }
}
