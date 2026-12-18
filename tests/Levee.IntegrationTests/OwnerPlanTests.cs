using Levee.Events;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary>What the owner grants, read from the options the Hosts compose with: each drain's login, once, and nothing a setting alone names.</summary>
public sealed class OwnerPlanTests
{
    private static LeveeOwnerPlan Plan(Action<LeveeOptions>? configure = null) =>
        LeveeOwnerPlan.Of(new ServiceCollection().AddLeveeOperations(new ConfigurationBuilder().Build(), configure));

    private static void Drain(EventsOptions events, string name, Action<DrainOptions> connect) =>
        events.Drain(name, EventsFrom.Now, _ => throw new InvalidOperationException("Not drained."), connect);

    [Fact]
    public void Each_drains_login_once_and_none_for_a_drain_connected_otherwise()
    {
        var plan = Plan(o => o.Events(e =>
        {
            Drain(e, "warehouse", d => d.Login = "drain");
            Drain(e, "workflows", d => d.Login = "drain");
            Drain(e, "audit", d => d.Login = "auditor");
            Drain(e, "own", d => d.ConnectionString = "Host=elsewhere");
        }));

        Assert.Equal(["drain", "auditor"], plan.DrainLogins);
    }

    [Fact]
    public void No_drain_declared_names_no_login()
    {
        Assert.Empty(Plan().DrainLogins);
        Assert.Empty(Plan(o => o.Events(_ => { })).DrainLogins);
    }

    [Fact]
    public void A_composition_of_no_module_holds_a_plan_of_no_drain() =>
        Assert.Empty(LeveeOwnerPlan.Of(new ServiceCollection().AddLevee(LeveeComposition.Catalog)).DrainLogins);

    [Fact]
    public void A_plan_of_no_drain_never_takes_the_place_of_a_compositions_whichever_is_registered_first()
    {
        void Declares(LeveeOptions o) => o.Events(e => Drain(e, "warehouse", d => d.Login = "drain"));
        var configuration = new ConfigurationBuilder().Build();

        var composedFirst = new ServiceCollection().AddLeveeOperations(configuration, Declares).AddLevee(LeveeComposition.Catalog);
        var composedAfter = new ServiceCollection().AddLevee(LeveeComposition.Catalog).AddLeveeOperations(configuration, Declares);

        Assert.Equal(["drain"], LeveeOwnerPlan.Of(composedFirst).DrainLogins);
        Assert.Equal(["drain"], LeveeOwnerPlan.Of(composedAfter).DrainLogins);
    }

    [Fact]
    public void A_pipeline_tests_plan_declares_the_drain_its_Hosts_own_settings_select()
    {
        // A setting only a web Host reads, as a deployment's environment gives it: ASPNETCORE_-prefixed.
        var key = $"HostPlan{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable($"ASPNETCORE_{key}__Login", "warehouse");
        try
        {
            var plan = LeveeHostPlan.Of<OwnerPlanTests>((services, configuration, environment) =>
            {
                Assert.True(environment.IsDevelopment());
                services.AddLeveeOperations(configuration, o => o.Events(e =>
                {
                    if (configuration[$"{key}:Login"] is { } login)
                    {
                        Drain(e, "warehouse", d => d.Login = login);
                    }
                }));
            });

            Assert.Equal(["warehouse"], plan.DrainLogins);
        }
        finally
        {
            Environment.SetEnvironmentVariable($"ASPNETCORE_{key}__Login", null);
        }
    }

    [Fact]
    public void Services_with_no_composition_of_the_apps_hold_no_plan() =>
        Assert.Throws<InvalidOperationException>(() => LeveeOwnerPlan.Of(new ServiceCollection()));

    [Fact]
    public void A_drain_given_two_connections_is_refused_as_it_is_declared() =>
        Assert.Throws<ArgumentException>(() => Plan(o => o.Events(e => Drain(e, "both", d =>
        {
            d.Login = "drain";
            d.ConnectionString = "Host=elsewhere";
        }))));
}
