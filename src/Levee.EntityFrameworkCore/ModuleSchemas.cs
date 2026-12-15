using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A Levee module's part of the app's database, installed after Levee's own by <see cref="LeveeSchema.Modules"/>. Its tables
/// take Levee's own policies (<see cref="LeveeSchema.PartitionIsolation"/>, <see cref="LeveeSchema.Isolation"/>, …), so the
/// runtime role's grants and the isolation check judge them as the app's; a table no role is granted is reached through the
/// module's functions alone, each declared with the role that executes it. Its version is its package's
/// (<see cref="LeveeModuleAttribute"/>): raised whenever <see cref="Install"/> makes something an earlier one didn't.
/// </summary>
internal abstract class ModuleSchema
{
    /// <summary>
    /// Its objects in <paramref name="schema"/>, made where they aren't and brought up to date where they are, never dropped or
    /// rewritten: safe to run again, and over what an earlier version, or Levee's core before the module was its own, made.
    /// Its security-definer functions are revoked from PUBLIC.
    /// </summary>
    public abstract string Install(string schema);

    /// <summary>The functions each role executes, by signature (<c>schema.name(type, type)</c>), granted after each reset of that role.</summary>
    public virtual IReadOnlyList<ModuleFunction> Functions(string schema) => [];

    /// <summary>
    /// The SQL states its functions raise of their own (<c>LV0xx</c>), each answered as the error it is wherever a composed module's
    /// function raises it: Levee's states are its own alone, and none is two owners'.
    /// </summary>
    public virtual IReadOnlyDictionary<string, Error> States { get; } = new Dictionary<string, Error>();

    /// <summary>
    /// The tables a drain's role reaches directly, each with what it may do there: granted after each reset of the role, and
    /// the whole of what <see cref="LeveeSchema.DrainGrants"/> lets it hold of them, through any grant. The runtime role
    /// reaches a module's table through Levee's isolation policies instead, which its grants and the isolation check judge.
    /// </summary>
    public virtual IReadOnlyList<ModuleTable> GrantedTables(string schema) => [];

    /// <summary>
    /// <paramref name="isolation"/> (<see cref="LeveeSchema.PartitionIsolation"/>, <see cref="LeveeSchema.Isolation"/>, …) on the
    /// module's <paramref name="table"/>, made again each install: Levee's own policies on it are dropped first, since a
    /// policy can't be made where it is, and the same transaction makes them again.
    /// </summary>
    protected static string Isolated(string table, string isolation) => LeveeSchema.Reisolated(table) + "\n" + isolation;

    /// <summary>Whether any of <paramref name="modules"/> declares a table or function for a drain's role: what its drains connect as.</summary>
    internal static bool DrainsRead(IEnumerable<LeveeModule> modules, string schema) =>
        modules.OfType<ISchemaModule>().Any(m => m.Schema.GrantedTables(schema).Any(t => t.Role == ModuleRole.Drain)
            || m.Schema.Functions(schema).Any(f => f.Role == ModuleRole.Drain));
}

/// <summary>A function of a module's that <paramref name="Role"/> executes.</summary>
internal sealed record ModuleFunction(ModuleRole Role, string Signature);

/// <summary>A table of a module's (<c>schema.name</c>) that <paramref name="Role"/> holds <paramref name="Privileges"/> on, and nothing more.</summary>
internal sealed record ModuleTable(ModuleRole Role, string Table, TablePrivileges Privileges);

/// <summary>What a role may do on a module's table, as Postgres names each privilege.</summary>
[Flags]
internal enum TablePrivileges
{
    None = 0,
    Select = 1,
    Insert = 2,
    Update = 4,
    Delete = 8,
}

/// <summary>The roles a module's functions are granted to: those whose grants Levee resets and gives back.</summary>
internal enum ModuleRole
{
    /// <summary>The app's runtime role, granted by <see cref="LeveeSchema.Grants(string, string)"/>.</summary>
    Runtime,

    /// <summary>A drain's role, granted by <see cref="LeveeSchema.DrainGrants"/>.</summary>
    Drain,
}

/// <summary>A Levee module with a part of the app's database.</summary>
internal interface ISchemaModule
{
    ModuleSchema Schema { get; }
}

/// <summary>
/// What a module holds its part of the database to, asked on the app role's own connection, in the transaction the unit of
/// work's checks run in: registered by its module, resolved in the scope those checks run in, so what the app registers after
/// composing (a source, a setting) is there.
/// </summary>
internal interface IModuleCheck
{
    /// <summary>Asked with the isolation check: at the Host's start, and before the first operation of a Host never started. Each refusal with its fix.</summary>
    Task<IReadOnlyList<string>> IsolationAsync(DbContext db, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Asked as the Host starts alone, with the rest of the start's problems. Each refusal with its fix.</summary>
    Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>
/// Generated: a Levee module the app's context's project references, so every root that has the context composes it (a Host,
/// the Tool, a test); a root composing a module with a schema its context's project doesn't is refused (LEVEE210).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeComposesModuleAttribute(Type module) : Attribute
{
    internal Type Module { get; } = module;
}

/// <summary>
/// Each composed module's schema at the Host's start: recorded here at its package's version or later, and every function its
/// runtime role executes granted. Levee's own, for every module with a schema; and the app's credential leads, which are kept
/// in the database API access installs, refused where the app doesn't compose it.
/// </summary>
internal sealed class ModulesAtStart(ComposedModules? composed = null, LeveeOptions? options = null) : IModuleCheck
{
    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        List<string> problems = [];
        if (options?.Leads.Rows.Any() == true && composed?.Provides<IApiKeys>() != true)
        {
            problems.Add(PostgresChecks.LeadsUncomposed.Format(options.Leads.Declared()));
        }
        foreach (var module in (composed?.All ?? []).Where(m => m is ISchemaModule && m.SchemaVersion > 0))
        {
            // Asked apart from the call: a statement naming a function that isn't there fails whatever branch would call it.
            var reader = await db.Database.SqlQuery<bool?>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select has_function_privilege(to_regprocedure('{schema}.levee_module_version(text)'), 'execute') as \"Value\"")).SingleAsync(ct);
            if (reader is null)
            {
                problems.Add(PostgresChecks.ModuleNotInstalled.Format(module.Name, schema));
                continue;
            }
            if (reader is false)
            {
                problems.Add(PostgresChecks.ModuleUngranted.Format(module.Name, $"{schema}.levee_module_version(text)"));
                continue;
            }
            var installed = await db.Database.SqlQuery<int?>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select {schema}.levee_module_version({{0}}) as \"Value\"", module.Name)).SingleAsync(ct);
            if (installed is not { } version)
            {
                problems.Add(PostgresChecks.ModuleNotInstalled.Format(module.Name, schema));
                continue;
            }
            if (version < module.SchemaVersion)
            {
                problems.Add(PostgresChecks.ModuleOlder.Format(module.Name, schema, version, module.SchemaVersion));
                continue;
            }
            var ungranted = new List<string>();
            foreach (var function in ((ISchemaModule)module).Schema.Functions(schema).Where(f => f.Role == ModuleRole.Runtime))
            {
                if (!await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                        $"select coalesce(has_function_privilege(to_regprocedure({{0}}), 'execute'), false) as \"Value\"", function.Signature)).SingleAsync(ct))
                {
                    ungranted.Add(function.Signature);
                }
            }
            if (ungranted.Count > 0)
            {
                problems.Add(PostgresChecks.ModuleUngranted.Format(module.Name, string.Join(", ", ungranted)));
            }
        }
        return problems;
    }

    /// <summary>Levee's own check of each module's schema, beside whatever each module registers.</summary>
    public static void Add(IServiceCollection services) =>
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, ModulesAtStart>());
}
