using Levee.Fixtures.Tally;
using Levee.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Modules.Tests;

/// <summary>
/// A module of Levee's own composed by the one reference to its package: listed for the owner's deploy step, registered
/// once with the options the app configured in code, and refused where the composition can't hold it.
/// </summary>
public sealed class CompositionTests
{
    private sealed class Named(string name, string[]? after = null, string[]? requires = null) : LeveeModule
    {
        internal override string Name => name;

        internal override IReadOnlyList<string> After => after ?? [];

        internal override IReadOnlyList<string> Requires => requires ?? [];
    }

    [Fact]
    public void The_one_reference_composes_the_module_for_the_owner_and_the_Host()
    {
        var tally = Assert.Single(LeveeComposition.Modules);

        Assert.IsType<TallyModule>(tally);
        Assert.Equal("tally", tally.Name);
        Assert.Equal(2, tally.SchemaVersion);
        Assert.Contains(typeof(LeveeComposition).Assembly.GetCustomAttributes(typeof(LeveeComposedModuleAttribute), false).Cast<LeveeComposedModuleAttribute>(),
            a => a.Name == "tally" && a.Schema == 2);
    }

    [Fact]
    public void The_modules_options_come_from_its_own_extension_delegates_included_and_its_registration_reads_them()
    {
        var configured = new ServiceCollection().AddLeveeOperations(configure: o => o.Tally(t => t.Greeting(name => $"Hi {name}!"))).BuildServiceProvider();
        var unconfigured = new ServiceCollection().AddLeveeOperations().BuildServiceProvider();

        Assert.Equal("Hi ada!", configured.GetRequiredService<TallyGreeting>().Greet("ada"));
        Assert.Equal("Hello, ada.", unconfigured.GetRequiredService<TallyGreeting>().Greet("ada"));
    }

    [Fact]
    public void A_second_composition_on_one_Hosts_services_is_refused()
    {
        var services = new ServiceCollection().AddLeveeOperations();

        var refused = Assert.Throws<InvalidOperationException>(() => services.AddLeveeOperations());

        Assert.Equal(ModuleChecks.ComposedTwice.Format(), refused.Message);
    }

    [Fact]
    public void Options_for_a_module_the_app_doesnt_compose_are_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeComposition(LeveeComposition.Catalog,
            o => o.Tally(t => t.Greeting(n => n)), new ConfigurationBuilder().Build(), []));

        Assert.Equal(ModuleChecks.OptionsUncomposed.Format(nameof(TallyOptions), "tally", "Levee.Fixtures.Tally"), refused.Message);
    }

    [Fact]
    public void Options_for_a_module_are_refused_where_the_app_composes_none()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLevee(LeveeComposition.Catalog, o => o.Tally(t => t.Greeting(n => n))));

        Assert.Equal(ModuleChecks.OptionsUncomposed.Format(nameof(TallyOptions), "tally", "Levee.Fixtures.Tally"), refused.Message);
    }

    [Fact]
    public void Modules_are_ordered_after_those_they_follow_else_by_name()
    {
        var ordered = ComposedModules.Ordered([new Named("c"), new Named("a", after: ["b"]), new Named("b", requires: ["c"]), new Named("d", after: ["zz"])]);

        Assert.Equal(["c", "b", "a", "d"], ordered.Select(m => m.Name));
    }

    [Fact]
    public void A_missing_requirement_two_modules_of_one_name_and_a_cycle_are_refused()
    {
        Assert.Equal(ModuleChecks.Unrequired.Format("a", "b"),
            Assert.Throws<InvalidOperationException>(() => ComposedModules.Ordered([new Named("a", requires: ["b"])])).Message);
        Assert.Equal(ModuleChecks.Twice.Format("a", "Levee.Modules.Tests, Levee.Modules.Tests"),
            Assert.Throws<InvalidOperationException>(() => ComposedModules.Ordered([new Named("a"), new Named("a")])).Message);
        Assert.Equal(ModuleChecks.Cycle.Format("a, b"),
            Assert.Throws<InvalidOperationException>(() => ComposedModules.Ordered([new Named("a", after: ["b"]), new Named("b", after: ["a"])])).Message);
    }

    [Fact]
    public void An_app_that_composes_no_module_installs_nothing()
    {
        Assert.Equal("", EntityFrameworkCore.LeveeSchema.Modules([]));
        Assert.Equal("", EntityFrameworkCore.LeveeSchema.Modules([new Named("schemaless")]));
    }
}
