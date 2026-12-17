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
    public void An_open_generic_resumable_handler_is_the_one_resolved_over_a_closed_one_that_reads_whole()
    {
        // Another's reading whole, closed; the module's own resumable one, open: the container resolves the open one, which serves.
        Assert.Empty(Problems(
            new ServiceDescriptor(typeof(ISubscriptionHandler<FollowLog, LogEntry>), typeof(System.Text.StringBuilder), ServiceLifetime.Scoped),
            new ServiceDescriptor(typeof(IResumableSubscriptionHandler<,>), typeof(AnyResumes<,>), ServiceLifetime.Scoped)));
        // The module's own reading whole, closed; another's resumable one, open: the open one is resolved, and refused.
        Assert.Single(Problems(
            new ServiceDescriptor(typeof(ISubscriptionHandler<FollowLog, LogEntry>), typeof(FollowLogHandler), ServiceLifetime.Scoped),
            new ServiceDescriptor(typeof(IResumableSubscriptionHandler<,>), typeof(Dictionary<,>), ServiceLifetime.Scoped)));
    }

    private sealed class AnyResumes<TSubscription, TItem> : IResumableSubscriptionHandler<TSubscription, TItem>
        where TSubscription : ISubscription<TItem>
    {
        public IAsyncEnumerable<Resumable<TItem>> SubscribeAsync(TSubscription subscription, SubscriptionContext context, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IAsyncEnumerable<Resumable<TItem>>?> ResumeAsync(TSubscription subscription, string after, SubscriptionContext context, CancellationToken ct) =>
            throw new NotSupportedException();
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
