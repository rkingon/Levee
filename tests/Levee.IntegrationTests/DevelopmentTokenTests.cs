using System.Net.Http.Headers;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.Generated;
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

    /// <summary>
    /// A Development token is staff where 0.17's mapping read staff of its claims: the caller and the subject once, in any
    /// case, a session, and nothing of a scope, a parent, a client, words or a holder; one naming any of those is no one.
    /// </summary>
    [Theory]
    [InlineData("staff", "StaffMember:ada")]
    [InlineData("staff-cased", "StaffMember:ada")]
    [InlineData("staff-scoped", "no one")]
    [InlineData("staff-worded", "no one")]
    [InlineData("staff-client", "no one")]
    [InlineData("staff-parent", "no one")]
    [InlineData("staff-held", "no one")]
    public async Task A_Development_token_is_staff_only_as_0_17_read_staff_of_its_claims(string token, string made)
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication().AddLeveeDevelopment();
        await using var host = builder.Build();
        host.UseAuthentication();
        host.MapGet("/who", async (HttpContext http) =>
            await CredentialMappings.SelectAsync(http) is { Stops: false } selection
            && await CredentialMappings.MapAsync(http, selection, view => ValueTask.FromResult(LeveeSignIn.Principal(view.User))) is { } principal
                ? $"{principal.GetType().Name}:{principal.Subject}" : "no one");
        await host.StartAsync(ct);
        using var http = host.GetTestClient();
        (string, string)[] staff = [("sub", "ada"), (LeveeClaims.Caller, "staff"), (LeveeClaims.SessionId, "s1")];
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LeveeDevelopmentToken.For(token switch
        {
            "staff" => staff,
            "staff-cased" => [("sub", "ada"), ("Levee_Caller", "staff"), (LeveeClaims.SessionId, "s1")],
            "staff-scoped" => [.. staff, (LeveeClaims.Scope, "acme")],
            "staff-worded" => [.. staff, (LeveeClaims.Access, "ops.write")],
            "staff-client" => [.. staff, (LeveeClaims.Client, "c")],
            "staff-parent" => [.. staff, (LeveeClaims.Parent, "org")],
            _ => [.. staff, (LeveeClaims.Holder, "agent")],
        }));

        Assert.Equal(made, await http.GetStringAsync("/who", ct));
    }

    [Fact]
    public void A_token_names_each_claim_once_with_a_value()
    {
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For());
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For(("sub", "ada"), ("sub", "bob")));
        Assert.Throws<ArgumentException>(() => LeveeDevelopmentToken.For(("sub", " ")));
    }
}
