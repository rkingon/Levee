using Examples.Composition;
using Examples.Contracts;
using Examples.Tests.Declared;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>What third-party clients reach of the app's: a tenant's name on the consent page, and a person's own consents.</summary>
public sealed class ConnectorsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_tenant_is_named_by_its_first_team_for_sign_in_alone()
    {
        var (tenant, ada) = ($"initech-{Guid.NewGuid():N}", new Person($"ada-{Guid.NewGuid():N}"));
        Assert.True((await Dispatcher.SendAsync(new FoundTenant(tenant, "Core"), ada, Ct)).IsSuccess);

        var named = await Dispatcher.SendAsync(new NameTenant(tenant), new SystemPrincipal(IdentitySender.Subject), Ct);
        var byMember = await Dispatcher.SendAsync(new NameTenant(tenant), ada, Ct);

        Assert.Equal("Core", named.Value);
        Outcomes.Failed(byMember, ErrorKind.Forbidden, "access.denied");
    }

    [Fact]
    public async Task An_organization_is_named_for_sign_in_alone_and_its_projects_listed_to_its_members_at_its_level()
    {
        var (acme, globex) = ($"org-{Guid.NewGuid():N}", $"org-{Guid.NewGuid():N}");
        var (ada, cy) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"cy-{Guid.NewGuid():N}"));
        await Owner.RunAsync(pipeline, $"""
            create table if not exists organization_profiles ("OrganizationId" text primary key, name text not null);
            {LeveeSchema.ParentWrites("organization_profiles", "OrganizationId")}
            create table if not exists projects ("Id" text primary key, "OrganizationId" text not null);
            {LeveeSchema.ParentIsolation("projects", "OrganizationId")}
            select set_config('levee.platform', 'on', true);
            insert into organization_profiles values ('{acme}', 'Acme');
            insert into projects values ('{acme}-rocket', '{acme}'), ('{acme}-comet', '{acme}'), ('{globex}-zephyr', '{globex}');
            """, Ct);
        await Dispatcher.SendAsync(new CreateOrganization(acme, ada.Subject), new SystemPrincipal("signup"), Ct);

        var named = await Dispatcher.SendAsync(new NameOrganization(acme), SignInCallers.ParentNaming<NameOrganization>(acme), Ct);
        var byMember = await Dispatcher.SendAsync(new NameOrganization(acme), ada, Ct);
        var projects = await Dispatcher.SendAsync(new OrganizationProjects(acme), ada, Ct);
        var stranger = await Dispatcher.SendAsync(new OrganizationProjects(acme), cy, Ct);

        Assert.Equal("Acme", named.Value);
        Outcomes.Failed(byMember, ErrorKind.Forbidden, "access.denied");
        Assert.Equal([$"{acme}-comet", $"{acme}-rocket"], projects.Value);
        Outcomes.Failed(stranger, ErrorKind.Forbidden, LeveeErrors.NotAMember);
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
