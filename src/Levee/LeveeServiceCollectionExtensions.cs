using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

public static class LeveeServiceCollectionExtensions
{
    /// <summary>
    /// The pipeline over <paramref name="catalog"/>. Called by the generated <c>AddLeveeOperations</c>, which also registers
    /// every handler; the app adds its <see cref="IAccessPolicy"/> and a unit of work (<c>AddLeveePostgres</c>).
    /// </summary>
    public static IServiceCollection AddLevee(this IServiceCollection services, OperationCatalog catalog, Action<LeveeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        var options = new LeveeOptions();
        configure?.Invoke(options);
        // A composition of no module: options configured for one are for a module nothing composes.
        Uncomposed(options, []);
        Add(services, catalog, options);
        // No module, so no drain: a Tool or a fixture reading the plan of an app that composes none grants nothing. Never in
        // place of a composition's, whichever was registered first: that would take back the drains it declares.
        if (!services.Any(d => d.ServiceType == typeof(LeveeOwnerPlan)))
        {
            services.AddSingleton(LeveeOwnerPlan.None);
        }
        return services;
    }

    /// <summary>
    /// As <see cref="AddLevee(IServiceCollection, OperationCatalog, Action{LeveeOptions}?)"/>, with the Levee modules the root
    /// composes, each registered once after the app's options: the generated <c>AddLeveeOperations</c>'s, never the app's (LEVEE020).
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IServiceCollection AddLeveeComposition(this IServiceCollection services, OperationCatalog catalog, Action<LeveeOptions>? configure,
        Microsoft.Extensions.Configuration.IConfiguration? configuration, IReadOnlyList<LeveeModule> modules)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(modules);
        // Its options and its catalog would be another call's: what a module registered would read neither.
        if (services.Any(d => d.ServiceType == typeof(ComposedModules)))
        {
            throw new InvalidOperationException(ModuleChecks.ComposedTwice.Format());
        }
        var options = new LeveeOptions();
        configure?.Invoke(options);
        var composed = new ComposedModules(modules);
        Uncomposed(options, composed.All);
        Add(services, catalog, options);
        services.AddSingleton(composed);
        foreach (var module in composed.All)
        {
            module.Register(services, configuration, options);
        }
        // What the owner grants for it, for a Tool that calls the same registration to read.
        // In place of an earlier AddLevee's plan of no drain; a second composition is refused above, so it's the only declaration.
        services.RemoveAll<LeveeOwnerPlan>();
        services.AddSingleton(LeveeOwnerPlan.Of(composed, options));
        ModuleRendezvous.Composed(services, composed);
        return services;
    }

    private static void Uncomposed(LeveeOptions options, IReadOnlyList<LeveeModule> composed)
    {
        if (options.Modules.FirstOrDefault(o => composed.All(m => m.Name != o.Module)) is { } configured)
        {
            throw new InvalidOperationException(ModuleChecks.OptionsUncomposed.Format(configured.GetType().Name, configured.Module, configured.GetType().Assembly.GetName().Name));
        }
    }

    private static IServiceCollection Add(IServiceCollection services, OperationCatalog catalog, LeveeOptions options)
    {
        RequestSpans.Listen();
        StartedChecks.Register(services);
        // Checked here: a detached teller has no caller to throw to.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.CredentialOpeningTimeout, TimeSpan.Zero, nameof(LeveeOptions.CredentialOpeningTimeout));
        services.AddSingleton(new OperationCatalogPart(catalog.All, catalog.Refusals, [.. catalog.AccessWords]));
        // The generated catalog, whatever was registered before: a catalog built by hand claims flags no rule checked.
        services.RemoveAll<OperationCatalog>();
        services.AddSingleton(provider =>
        {
            var parts = provider.GetServices<OperationCatalogPart>().ToList();
            return new OperationCatalog(parts.SelectMany(p => p.Operations), parts.SelectMany(p => p.Refusals), parts.SelectMany(p => p.Words));
        });
        services.AddSingleton(options);
        // The collection itself, read once the provider is built: what the Host registers after composing is the container's too.
        services.TryAddSingleton(new ComposedRegistrations(services));
        services.TryAddSingleton(TimeProvider.System);
        // Every port's setting and settings record before the first operation, however the process began: a host's start checks
        // them too where the unit of work registers that check, and a Tool checks each only as it resolves.
        // And what a module would hold that the app doesn't compose: an operation behind a flag would run for every tenant.
        services.AddSingleton(provider => Configured.Problems(provider, System.Reflection.Assembly.GetEntryAssembly())
                .Concat(PlanChecks.Problems(provider))
                .Concat(StaffCallers.Problems(provider.GetRequiredService<OperationCatalog>(), options))
                .Concat(ModuleOperations.Problems(provider.GetRequiredService<OperationCatalog>(), provider.GetService<ComposedModules>(),
                    provider.GetService<ComposedRegistrations>()))
                .ToList() is { Count: > 0 } problems
            ? throw new InvalidOperationException(string.Join(" ", problems))
            : Observing(ActivatorUtilities.CreateInstance<Dispatcher>(provider), ObservedEvents.In(provider),
                provider.GetService<IServiceProviderIsService>()?.IsService(typeof(IOperationOutcome)) == true,
                AccessGrants.Compose(provider, provider.GetRequiredService<OperationCatalog>()), provider.GetService<DevSink>()));
        services.TryAddSingleton<CredentialOpeningsTold>();
        services.TryAddSingleton<ICredentialHandover, CredentialHandover>();
        services.TryAddScoped<IExternalEffects, ExternalEffects>();
        services.AddScoped<CurrentOperation>();
        services.AddScoped<CurrentSubscription>();
        services.TryAddScoped<ICallerAddresses, CallerAddresses>();
        services.TryAddScoped<IPlans, UncomposedPlans>();
        services.TryAddSingleton<FlagDeclarations>();
        services.TryAddScoped<Flags>();
        services.TryAddScoped<IFlags>(provider => provider.GetRequiredService<Flags>());
        StartChecks.Add(services, new FlagsAtStart());
        services.TryAddSingleton<Meters>();
        // Where no drain takes observed events (Levee.Events registers its own where one does), a test's tap may.
        services.TryAddSingleton(provider => new ObservedEvents([], provider.GetRequiredService<LeveeOptions>().AppVersion, [.. provider.GetServices<IObservedTap>()]));
        services.TryAddSingleton<UsageRecording>();
        services.TryAddSingleton<IUsage, Usage>();
        StartChecks.Add(services, new MetersAtStart());
        StartChecks.Add(services, new AssignableAtStart());
        Gated(services, catalog.All);
        // Levee.Identity's Host side's where the process activates it (AddLeveeIdentity), whichever is registered first.
        services.TryAddScoped<IConsents, UnservedConsents>();
        services.TryAddScoped<IAddressHolders, UnservedAddressHolders>();
        services.TryAddScoped<ICallerAccount, UnservedCallerAccount>();
        return services;
    }

    private static Dispatcher Observing(Dispatcher dispatcher, ObservedEvents? events, bool outcomes, AccessGrants grants, DevSink? dev)
    {
        dispatcher.Grants = grants;
        dispatcher.Events = events;
        dispatcher.KeepsResults = outcomes;
        dispatcher.Dev = dev;
        return dispatcher;
    }

    /// <summary>
    /// More operations in the catalog: a test's own, on top of the app's composition. The catalog is the sum of every part;
    /// a name in two parts fails when it's first resolved.
    /// </summary>
    public static IServiceCollection AddLeveePart(this IServiceCollection services, IEnumerable<OperationDescriptor> operations) =>
        AddLeveePart(services, operations, []);

    /// <summary>
    /// More operations in the catalog, and the access words' lines their project declares (<see cref="AccessWordAttribute"/>),
    /// judged with every other part's: a word described in two parts fails when the catalog is first resolved.
    /// </summary>
    public static IServiceCollection AddLeveePart(this IServiceCollection services, IEnumerable<OperationDescriptor> operations,
        IEnumerable<KeyValuePair<string, string>> words)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(words);
        List<OperationDescriptor> part = [.. operations];
        Gated(services, part);
        return services.AddSingleton(new OperationCatalogPart(part, null, [.. words]));
    }

    /// <summary>
    /// The gate, where an operation is behind a flag: an admission that answers listing makes every listing the caller's, so
    /// it's registered only where there's one to hold. Levee.Plans registers it whatever its catalog.
    /// </summary>
    private static void Gated(IServiceCollection services, IEnumerable<OperationDescriptor> operations)
    {
        if (operations.Any(o => o.Get<GatedAttribute>() is not null))
        {
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdmission, FlagGate>());
        }
    }
}
