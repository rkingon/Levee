using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A module's subscription is held to the handler the dispatcher runs for it: a resumable one first, as it prefers.</summary>
public sealed class ModuleResumeTests
{
    private sealed class ProbeModule : LeveeModule
    {
        internal override string Name => "probe";

        internal override IReadOnlyList<Type> Provides => [];
    }

    private static IEnumerable<string> Problems(params ServiceDescriptor[] registered)
    {
        var catalog = new OperationCatalog([OperationDescriptor.CreateSubscription<FollowLog, LogEntry>("probe.log", "", "member", platform: false).OfModule("probe")]);
        IServiceCollection services = new ServiceCollection();
        foreach (var each in registered)
        {
            services.Add(each);
        }
        return ModuleOperations.Problems(catalog, new ComposedModules([new ProbeModule()]), new ComposedRegistrations(services));
    }

    [Fact]
    public void A_modules_own_resumable_handler_serves_its_subscription()
    {
        Assert.Empty(Problems(ServiceDescriptor.Scoped<IResumableSubscriptionHandler<FollowLog, LogEntry>, FollowLogHandler>()));
    }

    [Fact]
    public void A_resumable_handler_of_anothers_beside_the_modules_own_is_the_one_run_and_refused()
    {
        var problems = Problems(
            // The module's own, as a handler that reads whole: not the one run.
            new ServiceDescriptor(typeof(ISubscriptionHandler<FollowLog, LogEntry>), typeof(FollowLogHandler), ServiceLifetime.Scoped),
            ServiceDescriptor.Scoped(typeof(IResumableSubscriptionHandler<FollowLog, LogEntry>), _ => null!));

        Assert.Single(problems);
    }
}
