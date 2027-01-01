using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Levee.LeveeModule(typeof(Levee.Sandbox.SandboxModule), "sandbox", 1)]

namespace Levee.Sandbox;

/// <summary>
/// Levee's module of a deployed sandbox: a Host whose environment is named <c>Sandbox</c> answers its providers as Development
/// does (a stand-in, or the vendor's test environment or an emulator its settings name), captures every delivery, and keeps
/// what the stand-ins read (each provider's scenario and generation, each test person's state) and what it captured in the
/// sandbox's database, which every replica and job Host shares. Composed by referencing it from the project that declares the
/// app's context; in any other environment it changes nothing.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SandboxModule : LeveeModule, ISchemaModule
{
    ModuleSchema ISchemaModule.Schema { get; } = new SandboxSchema();

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options) =>
        services.TryAddSingleton(new SandboxDeclared(s => new PostgresStandInStore(s)));
}
