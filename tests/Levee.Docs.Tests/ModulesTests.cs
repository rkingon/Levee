namespace Levee.Docs.Tests;

/// <summary>The module pages' facts, each rendered from <see cref="Modules"/> and held to it.</summary>
public sealed class ModulesTests
{
    [Fact]
    public void The_capability_graphs_modules_are_what_each_package_declares() =>
        Repo.HoldsBlock("docs/module-capabilities.md", "modules", Modules.CapabilitiesTable());

    [Fact]
    public void The_modules_page_names_every_module_and_what_a_Host_calls_of_its_Host_side() =>
        Repo.HoldsBlock("docs/modules.md", "modules", Modules.ModulesTable());

    [Fact]
    public void Every_module_package_is_read_and_each_Host_side_has_something_a_Host_calls()
    {
        Assert.Equal(Inventory.Packages.Where(p => p.Group == Inventory.Group.Module).Select(p => p.Id).Order(StringComparer.Ordinal),
            Modules.All.Select(m => m.Package));
        Assert.Equal(Inventory.Packages.Count(p => p.Group == Inventory.Group.HostSide), Modules.All.Count(m => m.HostSide is not null));
        Assert.All(Modules.All.Where(m => m.HostSide is not null), m =>
            Assert.True(m.Activation.Count + m.Mapping.Count > 0, $"{m.HostSide} declares no Add… or Map… a Host would call (LEVEE196)."));
    }

    [Fact]
    public void The_facts_are_read_from_the_packages_as_they_are()
    {
        var inbound = Modules.All.Single(m => m.Package == "Levee.Inbound");
        var apiAccess = Modules.All.Single(m => m.Package == "Levee.ApiAccess");
        var plans = Modules.All.Single(m => m.Package == "Levee.Plans");

        Assert.Equal(("inbound", "Levee.Inbound.Host", true), (inbound.Id, inbound.HostSide, inbound.Jobs));
        Assert.Empty(inbound.Activation);
        Assert.Equal(["`MapLeveeWebhook<TSource>` on `IEndpointRouteBuilder`"], inbound.Mapping);
        Assert.Equal(["`AddLeveeApiKeys` on `AuthenticationBuilder`"], apiAccess.Activation);
        Assert.Empty(apiAccess.Mapping);
        Assert.Equal((null, false), (plans.HostSide, plans.Jobs));
        Assert.Equal(["IPlans"], plans.Provides);
    }

    [Fact]
    public void A_mapping_on_a_type_implementing_the_Hosts_endpoints_is_a_mapping_as_LEVEE196_reads_it()
    {
        Assert.True(Modules.Maps(typeof(Microsoft.AspNetCore.Builder.WebApplication)));
        Assert.False(Modules.Maps(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection)));
    }
}
