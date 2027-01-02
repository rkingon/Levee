using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Levee.LeveeModule(typeof(Levee.Plans.PlansModule), "plans", Levee.Plans.PlansSchema.Version, Provides = [typeof(Levee.IPlans)])]

namespace Levee.Plans;

/// <summary>
/// Levee's module of what the platform decides for each tenant: the plan it's on, the flags that turns on and the quota limits
/// it allows, the platform's own setting of a flag for it, and its settings. Kept in three tables each partition reads its own
/// rows of and only a platform operation writes; read in the operation's own transaction. In every process that composes it:
/// <see cref="IPlans"/>, its answer to a flag the app's own source leaves to it, the gate refusing an operation behind a flag
/// that's off, and each scope-counted quota's limit by the partition's plan. Composed by referencing it from the project that
/// declares the app's context; an app never names it.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PlansModule : LeveeModule, ISchemaModule
{
    ModuleSchema ISchemaModule.Schema { get; } = new PlansSchema();

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.TryAddSingleton<PlanDeclarations>();
        services.TryAddScoped<PlanReader>();
        // In place of core's stand-in, which refuses every call where the app doesn't compose this module.
        services.Replace(ServiceDescriptor.Scoped<IPlans, TenantPlans>());
        services.TryAddScoped<IQuotaLimits, PlanLimits>();
        services.TryAddScoped<IModuleFlags, PlanFlags>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdmission, FlagGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, PlansCheck>());
    }
}
