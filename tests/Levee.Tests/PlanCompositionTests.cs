using Fixture = Levee.Fixtures.Plans;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// What only Levee.Plans holds, declared in an app that doesn't compose it: an operation behind a flag nothing answers would
/// run for every tenant, and a plan's limit would leave its quota at the declared one, so the dispatcher refuses to be made.
/// </summary>
public sealed class PlanCompositionTests
{
    private static OperationDescriptor Of<TOperation>(string name) where TOperation : class, IOperation<int> =>
        OperationDescriptor.Create<TOperation, int>(name, "", "member", Effects.Read, Idempotency.Safe, platform: false,
            metadata: [.. typeof(TOperation).GetCustomAttributes(inherit: false).OfType<Attribute>()]);

    [Fact]
    public void A_gate_and_a_plans_limit_without_the_module_are_each_refused_and_with_it_neither_is()
    {
        var catalog = new OperationCatalog([Of<Fixture.Export>("probe.export"), Of<Fixture.Lookup>("probe.lookup")]);

        var refused = PlanChecks.Problems(catalog, composed: false, sourced: false);

        Assert.Contains(refused, p => p.StartsWith("probe.export declares [Gated(typeof(CsvExports))], and the app doesn't compose Levee.Plans", StringComparison.Ordinal));
        Assert.Contains(refused, p => p.StartsWith("Free declares [PlanLimit(...)], and the app doesn't compose Levee.Plans", StringComparison.Ordinal));
        Assert.All(refused, p => Assert.Contains("Fix: reference Levee.Plans from the Adapter project that declares the app's context", p, StringComparison.Ordinal));
        Assert.Empty(PlanChecks.Problems(catalog, composed: true, sourced: false));
        Assert.Empty(PlanChecks.Problems(catalog, composed: true, sourced: true));
    }

    [Fact]
    public void The_apps_flag_source_answers_a_gate_and_never_a_plans_limit()
    {
        var catalog = new OperationCatalog([Of<Fixture.Export>("probe.export"), Of<Fixture.Lookup>("probe.lookup")]);

        var refused = PlanChecks.Problems(catalog, composed: false, sourced: true);

        Assert.DoesNotContain(refused, p => p.Contains("[Gated(typeof(CsvExports))], and the app doesn't compose", StringComparison.Ordinal));
        Assert.Contains(refused, p => p.StartsWith("Free declares [PlanLimit(...)], and the app doesn't compose Levee.Plans", StringComparison.Ordinal));
    }

    [Fact]
    public void The_dispatcher_of_an_app_that_doesnt_compose_the_module_isnt_made()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLevee(new OperationCatalog([Of<Fixture.Export>("probe.export")]));
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Dispatcher>());

        Assert.Contains("probe.export declares [Gated(typeof(CsvExports))]", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IPlans_where_the_module_isnt_composed_says_how_to_compose_it()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => new UncomposedPlans().IsOnAsync<Fixture.CsvExports>(TestContext.Current.CancellationToken));

        Assert.StartsWith("IPlans was asked whether CsvExports is on, and the app doesn't compose Levee.Plans", refused.Message, StringComparison.Ordinal);
    }
}
