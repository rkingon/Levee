using Levee.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Levee.IntegrationTests;

/// <summary>A code's flow is its challenge's alone: two tabs' flows never share a cookie, however close their challenges.</summary>
public sealed class CodeFlowTests
{
    [Fact]
    public void Two_flows_challenged_in_the_same_millisecond_each_keep_and_read_their_own()
    {
        using var services = new ServiceCollection().AddSingleton(TimeProvider.System).AddSingleton(new Levee.Identity.LeveeIdentityOptions()).AddDataProtection().Services.BuildServiceProvider();
        var at = DateTimeOffset.UtcNow;
        var (first, second) = (Guid.CreateVersion7(at), Guid.CreateVersion7(at));
        var keeping = new DefaultHttpContext { RequestServices = services };
        new CodeFlow(CodeChannel.Email, "first@example.test", CodePurpose.SignIn, first, "/").Keep(keeping);
        new CodeFlow(CodeChannel.Email, "second@example.test", CodePurpose.SignIn, second, "/").Keep(keeping);
        var kept = SetCookieHeaderValue.ParseList([.. keeping.Response.Headers.SetCookie.OfType<string>()]);

        Assert.Equal(2, kept.Select(c => c.Name.Value).Distinct().Count());
        Assert.Equal("first@example.test", AddressOf(first));
        Assert.Equal("second@example.test", AddressOf(second));

        string? AddressOf(Guid challenge)
        {
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Headers.Cookie = string.Join("; ", kept.Select(c => $"{c.Name}={c.Value}"));
            http.Request.QueryString = QueryString.Create(CodeFlow.Field, challenge.ToString());
            return CodeFlow.Read(http, named: true)?.Address;
        }
    }
}
