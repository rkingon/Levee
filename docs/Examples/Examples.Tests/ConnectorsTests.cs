using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>What third-party clients reach of the app's: a tenant's name on the consent page, and a person's own consents.</summary>
[Collection(PipelineFixture.Name)]
public sealed class ConnectorsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_tenant_is_named_by_its_first_team_for_sign_in_alone()
    {
        var (tenant, ada) = ($"initech-{Guid.NewGuid():N}", new Person($"ada-{Guid.NewGuid():N}"));
        Assert.True((await Dispatcher.SendAsync(new FoundTenant(tenant, "Core"), ada, Ct)).IsSuccess);

        var named = await Dispatcher.SendAsync(new NameTenant(tenant), new SystemPrincipal("levee.identity"), Ct);
        var byMember = await Dispatcher.SendAsync(new NameTenant(tenant), ada, Ct);

        Assert.Equal("Core", named.Value);
        Outcomes.Failed(byMember, ErrorKind.Forbidden, "access.denied");
    }

    [Fact]
    public async Task A_person_lists_and_revokes_only_their_own_consents()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");

        var mine = await Dispatcher.SendAsync(new MyConnectedApps(), ada, Ct);
        var revoked = await Dispatcher.SendAsync(new RevokeConnectedApp(Guid.NewGuid()), ada, Ct);

        Assert.Empty(mine.Value);
        Assert.False(revoked.Value);
    }
}
