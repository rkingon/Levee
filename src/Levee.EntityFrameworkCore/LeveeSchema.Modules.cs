namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each Levee module installed here, at the version of its schema the owner last installed.</summary>
    internal const string ModuleTable = "levee_module";

    /// <summary>The functions each installed module's roles execute, which the roles' grants give back after their reset.</summary>
    internal const string ModuleFunctionTable = "levee_module_function";

    /// <summary>The tables each installed module's drain role reaches, with what it may do there: what the drain's grants give and allow.</summary>
    internal const string ModuleTableTable = "levee_module_table";

    /// <summary>
    /// The Levee modules the app composes, installed after Levee's own schema, run by the owner after the app's migrations and
    /// before the roles' grants, every deploy: <c>LeveeSchema.Modules(LeveeComposition.Modules)</c> in the Tool. Each module's
    /// schema in the order they follow one another, recorded with its version and the functions its roles execute, which
    /// <see cref="Grants(string, string)"/> and <see cref="DrainGrants"/> give back. Safe to run again. One statement under the
    /// owner's locks: two owners at once take turns, and a module that fails leaves every one as it was, however the statement is
    /// run (a migration's script, <c>psql</c>, a command). Refused, before anything changes, where Levee's own schema doesn't record
    /// modules yet, or where a module's installed schema is newer than its package here. Empty where the app composes none: a
    /// module it doesn't compose installs nothing.
    /// </summary>
    public static string Modules(IEnumerable<LeveeModule> modules, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(modules);
        Identifier(schema, nameof(schema));
        var installed = ComposedModules.Ordered([.. modules])
            .Select(m => (Module: m, Schema: (m as ISchemaModule)?.Schema))
            .Where(m => m.Schema is not null && m.Module.SchemaVersion > 0)
            .Select(m => new InstalledModule(m.Module.Name, m.Module.SchemaVersion, m.Schema!))
            .ToList();
        return installed.Count == 0 ? "" : $"""
            do $levee_modules$
            begin
            {ModuleInstall(schema, installed)}
            end $levee_modules$;
            """;
    }

    /// <summary>A module's schema at the version its package installs.</summary>
    internal sealed record InstalledModule(string Name, int Version, ModuleSchema Schema);

    /// <summary>
    /// The statements of a PL/pgSQL block that install <paramref name="installed"/>: the owner's locks, the leads' first (every
    /// owner's step takes it before the modules' and before any DDL, so no two wait on each other in turn), each module's version
    /// checked before any is installed, then each installed and recorded. A block, never a batch: one statement holds its locks
    /// to its end wherever it runs, and a bare <c>select</c> would have nowhere to put its row inside a migration's script.
    /// </summary>
    internal static string ModuleInstall(string schema, IReadOnlyList<InstalledModule> installed)
    {
        foreach (var module in installed)
        {
            ModuleName(module.Name);
        }
        var checks = string.Concat(installed.Select(m => $"""
                if exists (select from {schema}.{ModuleTable} where name = '{m.Name}' and version > {m.Version}) then
                  raise exception 'Levee''s module {m.Name} in {schema} is from a newer release than this one (its schema version %, this package''s {m.Version})',
                      (select version from {schema}.{ModuleTable} where name = '{m.Name}')
                    using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
                end if;

            """));
        var recorded = string.Concat(installed.Select(m =>
        {
            var functions = m.Schema.Functions(schema);
            foreach (var function in functions)
            {
                Signature(function.Signature);
            }
            var tables = m.Schema.GrantedTables(schema);
            foreach (var table in tables)
            {
                Granted(m.Name, table);
            }
            return $"""
                insert into {schema}.{ModuleTable} (name, version) values ('{m.Name}', {m.Version})
                  on conflict (name) do update set version = excluded.version, installed_at = now();
                delete from {schema}.{ModuleFunctionTable} where module = '{m.Name}';
                {string.Concat(functions.Select(f => $"""
                    insert into {schema}.{ModuleFunctionTable} (module, role, function) values ('{m.Name}', '{Role(f.Role)}', '{f.Signature}');
                    revoke all on function {f.Signature} from public;

                    """))}
                delete from {schema}.{ModuleTableTable} where module = '{m.Name}';
                {string.Concat(tables.Select(t => $"""
                    insert into {schema}.{ModuleTableTable} (module, role, relation, privileges) values ('{m.Name}', '{Role(t.Role)}', '{t.Table}', array[{Privileges(t.Privileges)}]);

                    """))}
                """;
        }));
        return $"""
              perform {CredentialLeadsLock};
              perform pg_advisory_xact_lock({ModulesLock});
              if to_regclass('{schema}.{ModuleTable}') is null or to_regclass('{schema}.{ModuleTableTable}') is null then
                raise exception 'Levee''s schema in {schema} records no modules (an installation from before 0.17.0, or none)'
                  using hint = 'Fix: as the owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) before Levee''s modules.';
              end if;
            {checks}{string.Concat(installed.Select(m => m.Schema.Install(schema) + "\n"))}{recorded}
            """;
    }

    /// <summary>Taken by every install of Levee's modules, whatever its schema: what installs them, and their records, take turns.</summary>
    private const long ModulesLock = 0x4c65766565_4d6f64;

    /// <summary>
    /// Where Levee's modules are recorded (0.17.0), installed with Levee's own schema: owner-only, the runtime role reading a
    /// module's version through <c>levee_module_version</c> alone, as the Host's start asks it.
    /// </summary>
    private static string ModuleRegistry(string schema) => $$"""
            create table if not exists {{schema}}.{{ModuleTable}} (
              name text primary key check (name ~ '^[a-z][a-z0-9_]{0,62}$'),
              version integer not null check (version > 0),
              installed_at timestamptz not null default now()
            );
            create table if not exists {{schema}}.{{ModuleFunctionTable}} (
              module text not null references {{schema}}.{{ModuleTable}} (name),
              role text not null check (role in ('runtime', 'drain')),
              function text not null check (function <> ''),
              primary key (module, role, function)
            );
            create table if not exists {{schema}}.{{ModuleTableTable}} (
              module text not null references {{schema}}.{{ModuleTable}} (name),
              role text not null check (role = 'drain'),
              relation text not null check (relation <> ''),
              privileges text[] not null check (cardinality(privileges) > 0 and privileges <@ array['SELECT', 'INSERT', 'UPDATE', 'DELETE']),
              primary key (module, role, relation)
            );
            revoke all on table {{schema}}.{{ModuleTable}}, {{schema}}.{{ModuleFunctionTable}}, {{schema}}.{{ModuleTableTable}} from public;
            create or replace function {{schema}}.levee_module_version(p_name text) returns integer language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.version from {{schema}}.{{ModuleTable}} m where m.name = p_name $$;
            revoke all on function {{schema}}.levee_module_version(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{schema}}.levee_module_version(text) to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Each function the installed modules recorded for <paramref name="role"/>'s kind, granted to it: part of a <c>do</c> block that
    /// declares <c>r record</c>, after the role's reset. A module recorded before its function was dropped grants nothing for it.
    /// </summary>
    private static string ModuleFunctionGrants(string schema, string role, ModuleRole kind) => $"""
              if to_regclass('{schema}.{ModuleFunctionTable}') is not null then
                for r in select f.function from {schema}.{ModuleFunctionTable} f where f.role = '{Role(kind)}' order by f.function loop
                  if to_regprocedure(r.function) is not null then
                    execute format('grant execute on function %s to {role}', to_regprocedure(r.function));
                  end if;
                end loop;
              end if;
            """;

    /// <summary>
    /// Each table the installed modules recorded for a drain's role, granted what each was declared: part of a <c>do</c> block
    /// that declares <c>r record</c>, after the role's reset. A table since dropped grants nothing.
    /// </summary>
    private static string ModuleTableGrants(string schema, string role) => $"""
              if to_regclass('{schema}.{ModuleTableTable}') is not null then
                for r in select t.relation, t.privileges from {schema}.{ModuleTableTable} t where t.role = 'drain' order by t.relation loop
                  if to_regclass(r.relation) is not null then
                    execute format('grant %s on %s to {role}', array_to_string(r.privileges, ', '), to_regclass(r.relation));
                  end if;
                end loop;
              end if;
            """;

    /// <summary>
    /// Every (table, privilege) the installed modules allow a drain's role, as <c>oid:PRIVILEGE</c>, into <c>allowed text[]</c>: part of
    /// a <c>do</c> block that declares it, read by the allow-list over the role's effective privileges. Empty without the registry.
    /// </summary>
    private static string ModuleTablesAllowed(string schema) => $"""
              allowed := array[]::text[];
              if to_regclass('{schema}.{ModuleTableTable}') is not null then
                select coalesce(array_agg(to_regclass(t.relation)::oid::text || ':' || p), array[]::text[]) into allowed
                  from {schema}.{ModuleTableTable} t cross join unnest(t.privileges) p
                  where t.role = 'drain' and to_regclass(t.relation) is not null;
              end if;
            """;

    /// <summary>Levee's own policies on <paramref name="table"/> dropped, where it's there, for them to be made again.</summary>
    internal static string Reisolated(string table)
    {
        var literal = Relation(table, nameof(table)).Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            begin
              if to_regclass('{literal}') is not null then
            {DropLevees($"'{literal}'::regclass")}
              end if;
            end $levee$;
            """;
    }

    private static string Role(ModuleRole role) => role == ModuleRole.Runtime ? "runtime" : "drain";

    private static string Privileges(TablePrivileges privileges) => string.Join(", ",
        new[] { TablePrivileges.Select, TablePrivileges.Insert, TablePrivileges.Update, TablePrivileges.Delete }
            .Where(p => privileges.HasFlag(p)).Select(p => $"'{p.ToString().ToUpperInvariant()}'"));

    /// <summary>A table a module declares for a role: a drain's, schema-qualified, granted something.</summary>
    private static void Granted(string module, ModuleTable table)
    {
        if (table.Role != ModuleRole.Drain)
        {
            throw new ArgumentException($"Levee's module {module} declares the table {table.Table} for the runtime role, which reaches a module's table through Levee's isolation policies, never a grant of the module's.", nameof(table));
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(table.Table, "^[a-z_][a-z0-9_]*\\.[a-z_][a-z0-9_]*$"))
        {
            throw new ArgumentException($"'{table.Table}' isn't a table as a module declares one: schema.name.", nameof(table));
        }
        if (table.Privileges == TablePrivileges.None || (table.Privileges & ~(TablePrivileges.Select | TablePrivileges.Insert | TablePrivileges.Update | TablePrivileges.Delete)) != 0)
        {
            throw new ArgumentException($"Levee's module {module} declares the table {table.Table} with no privilege, or one Postgres doesn't name.", nameof(table));
        }
    }

    private static void ModuleName(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException($"'{name}' isn't a Levee module's name: lower-case letters, digits and underscores, from a letter.", nameof(name));
        }
    }

    /// <summary>A function's signature as SQL names it, written into a literal: schema-qualified, its arguments' types alone.</summary>
    private static void Signature(string signature)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(signature, @"^[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*\(([a-z_][a-z0-9_ ]*(\[\])?(, [a-z_][a-z0-9_ ]*(\[\])?)*)?\)$"))
        {
            throw new ArgumentException($"'{signature}' isn't a function's signature as a module declares one: schema.name(type, type).", nameof(signature));
        }
    }
}
