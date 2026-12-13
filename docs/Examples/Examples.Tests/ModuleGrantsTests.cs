using Examples.Application;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>A module's word, granted by its grant and accepted by the app's policy, through the composed pipeline.</summary>
[Collection(PipelineFixture.Name)]
public sealed class ModuleGrantsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task The_modules_system_routes_a_sign_in_and_no_one_else_does()
    {
        var routed = await Dispatcher.SendAsync(new RouteSignIn("acme.example"), new SystemPrincipal("examples.sso"), Ct);
        var refused = await Dispatcher.SendAsync(new RouteSignIn("acme.example"), new Operator("ops-1"), Ct);

        Assert.True(routed.IsSuccess, routed.Error?.Message);
        Assert.Equal("access.denied", refused.Error?.Code);
    }
}
