using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Levee.LeveeModule(typeof(Levee.Identity.IdentityModule), Levee.Identity.IdentityModuleSchema.Name, Levee.Identity.IdentityModuleSchema.Version,
    Provides = [typeof(Levee.IStaff)])]

namespace Levee.Identity;

/// <summary>
/// Sign-in, a module of Levee's own: what every process composing the app needs of it, the platform's staff (<see cref="IStaff"/>,
/// declared <c>o.Staff()</c>) and where a supplied scheme's secret is sealed (<c>AddLeveeSchemeSecrets</c>). What only a Host serves
/// (Identity's users, OpenIddict's server, the sign-in pages, a store and a role of their own) is its Host side's,
/// <c>Levee.Identity.Host</c>, which a Host activates with <c>builder.AddLeveeHost(host =&gt; host.Identity(...))</c> and maps with <c>app.MapLeveeHost()</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class IdentityModule : LeveeModule, ISchemaModule
{
    ModuleSchema ISchemaModule.Schema => new IdentityModuleSchema();

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.AddSingleton(options.Module<StaffOptions>());
        // In place of core's refusal, whichever of the two is registered first.
        services.Replace(ServiceDescriptor.Scoped<IStaff, PostgresStaff>());
        services.TryAddScoped<IStaffStore, PostgresStaffStore>();
        services.TryAddScoped<IStaffApprovals, PostgresStaffApprovals>();
        services.TryAddScoped<PostgresStaffConnections>();
        services.TryAddScoped<PostgresAccountEndings>();
    }
}

/// <summary>Whether the app keeps the platform's staff, as <c>o.Staff()</c> declares.</summary>
internal sealed class StaffOptions : LeveeModuleOptions
{
    public StaffOptions()
        : base(IdentityModuleSchema.Name)
    {
    }

    public bool Declared { get; set; }
}
