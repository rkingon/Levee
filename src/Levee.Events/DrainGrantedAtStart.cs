using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Events;

/// <summary>
/// Each drain's role, as a Host starts, asked as itself whether it holds what the drains' grants give it. The role's name is
/// the app's, so its grants are the owner's deploy step, which no module's install can take; and every process composing a
/// drain places its cursor as it starts, so a role left ungranted, or a login left unset, would fail there and at every run
/// after, on an error that names no step. Run before any hosted service, after the TLS gate.
/// </summary>
internal sealed class DrainGrantedAtStart : ILeveeStartCheck
{
    public static readonly DrainGrantedAtStart Instance = new();

    public async Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var drain in services.GetServices<DrainRegistration>())
        {
            NpgsqlDataSource source;
            try
            {
                source = services.GetRequiredService<DrainSources>()[drain.Name];
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                problems.Add(DrainChecks.SourceUnmade.Format(drain.Name, e.Message));
                continue;
            }
            try
            {
                if (await ProblemAsync(source, drain.Name, drain.Options.Schema, ct) is { } problem)
                {
                    problems.Add(problem);
                }
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException)
            {
                problems.Add(DrainChecks.Unreached.Format(drain.Name, e.Message));
            }
        }
        return problems;
    }

    /// <summary>
    /// What's wrong with the role, in the order its fixes go: a role that isn't one of its own, a schema or an object of
    /// the module's that isn't there (which no grant makes), then what <c>LeveeSchema.DrainGrants</c> gives it and it lacks.
    /// </summary>
    private static async Task<string?> ProblemAsync(NpgsqlDataSource source, string drain, string schema, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        string role;
        // The runtime role is the one Levee's grants name (levee_runtime(), as DrainGrants reads it); the jobs role the one
        // Oxbow's worker policy, under Levee's guard, names.
        bool exists, usage, callable, jobs;
        await using (var who = new NpgsqlCommand("""
            select current_user::text, to_regnamespace($1) is not null, coalesce(has_schema_privilege(to_regnamespace($1), 'USAGE'), false),
              case when has_schema_privilege(to_regnamespace($1), 'USAGE') then coalesce(has_function_privilege(to_regprocedure($2), 'EXECUTE'), false) else false end,
              exists (select from pg_catalog.pg_policy p join pg_catalog.pg_trigger t on t.tgrelid = p.polrelid and t.tgname = 'levee_oxbow_enqueue'
                      where p.polname = 'levee_oxbow_worker' and (select r.oid from pg_catalog.pg_roles r where r.rolname = current_user) = any(p.polroles))
            """, connection))
        {
            who.Parameters.AddWithValue(schema);
            who.Parameters.AddWithValue($"{schema}.levee_runtime()");
            await using var read = await who.ExecuteReaderAsync(ct);
            await read.ReadAsync(ct);
            (role, exists, usage, callable, jobs) = (read.GetString(0), read.GetBoolean(1), read.GetBoolean(2), read.GetBoolean(3), read.GetBoolean(4));
        }
        var runtime = false;
        // Called by name only once it's there and the schema is a plain identifier, as every grant of Levee's names it.
        if (callable && Plain(schema))
        {
            await using var named = new NpgsqlCommand($"select {schema}.levee_runtime() = current_user::text", connection);
            runtime = (bool)(await named.ExecuteScalarAsync(ct))!;
        }
        if (runtime || jobs)
        {
            return DrainChecks.NotItsOwn.Format(drain, role, runtime ? "the app's runtime role" : "the jobs role");
        }
        if (!exists)
        {
            return DrainChecks.Uninstalled.Format(drain, schema, $"the schema {schema}");
        }
        if (!usage)
        {
            return DrainChecks.Ungranted.Format(drain, role, $"usage on schema {schema}", schema);
        }
        // Asked once the schema is the role's to use: naming an object in one it can't is refused, not answered.
        var events = new EventsSchema();
        var needed = new List<Needed>();
        foreach (var audit in new[] { LeveeSchema.AuditTable, LeveeSchema.AuditAggregateTable }.Select(t => $"{schema}.{t}"))
        {
            needed.Add(new(audit, "to_regclass({0})", $"select on {audit}", "has_table_privilege(to_regclass({0}), 'SELECT')"));
            // DrainGrants' own policy: this role's, for select, permissive, every row. Its name as Postgres keeps it, cut to 63 bytes.
            needed.Add(new(audit, "to_regclass({0})", $"its policy levee_drain_{{0}} on {audit}", """
                exists (select from pg_catalog.pg_policy p where p.polrelid = to_regclass({0}) and p.polname = left('levee_drain_' || current_user, 63)
                  and p.polroles = array[(select r.oid from pg_catalog.pg_roles r where r.rolname = current_user)] and p.polcmd = 'r' and p.polpermissive
                  and pg_catalog.pg_get_expr(p.polqual, p.polrelid) = 'true')
                """));
        }
        foreach (var table in events.GrantedTables(schema).Where(t => t.Role == ModuleRole.Drain))
        {
            foreach (var (_, privilege) in Privileges.Where(p => table.Privileges.HasFlag(p.Flag)))
            {
                needed.Add(new(table.Table, "to_regclass({0})", $"{privilege.ToLowerInvariant()} on {table.Table}", $"has_table_privilege(to_regclass({{0}}), '{privilege}')"));
            }
        }
        foreach (var function in events.Functions(schema).Where(f => f.Role == ModuleRole.Drain))
        {
            needed.Add(new(function.Signature, "to_regprocedure({0})", $"execute on {function.Signature}", "has_function_privilege(to_regprocedure({0}), 'EXECUTE')"));
        }
        string At(string sql, int i) => string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, $"${i + 1}");
        await using var held = new NpgsqlCommand(
            $"select {string.Join(", ", needed.Select((n, i) => $"{At(n.Found, i)} is not null, coalesce({At(n.Held, i)}, false)"))}", connection);
        foreach (var n in needed)
        {
            held.Parameters.AddWithValue(n.Name);
        }
        await using var answers = await held.ExecuteReaderAsync(ct);
        await answers.ReadAsync(ct);
        var missing = needed.Where((_, i) => !answers.GetBoolean(2 * i)).Select(n => n.Name).Distinct().ToList();
        if (missing.Count > 0)
        {
            return DrainChecks.Uninstalled.Format(drain, schema, string.Join(", ", missing));
        }
        var lacked = needed.Where((_, i) => !answers.GetBoolean(2 * i + 1)).Select(n => string.Format(System.Globalization.CultureInfo.InvariantCulture, n.What, role)).ToList();
        if (lacked.Count > 0)
        {
            return DrainChecks.Ungranted.Format(drain, role, string.Join(", ", lacked), schema);
        }
        await answers.DisposeAsync();
        // A restrictive policy is ANDed with the drain's own, so one that applies to the role hides rows the drain would
        // skip past unseen; DrainGrants takes back grants, never another's policy.
        await using var narrowing = new NpgsqlCommand("""
            select string_agg(format('%s on %s', p.polname, p.polrelid::regclass), ', ' order by p.polrelid::regclass::text, p.polname)
            from pg_catalog.pg_policy p
            where p.polrelid in (to_regclass($1), to_regclass($2)) and not p.polpermissive and p.polcmd in ('r', '*')
              and pg_catalog.pg_get_expr(p.polqual, p.polrelid) is distinct from 'true'
              and (0 = any(p.polroles) or exists (select from unnest(p.polroles) r where r <> 0 and pg_catalog.pg_has_role(current_user, r, 'MEMBER')))
            """, connection);
        narrowing.Parameters.AddWithValue($"{schema}.{LeveeSchema.AuditTable}");
        narrowing.Parameters.AddWithValue($"{schema}.{LeveeSchema.AuditAggregateTable}");
        return await narrowing.ExecuteScalarAsync(ct) is string narrowed ? DrainChecks.Narrowed.Format(drain, role, narrowed) : null;
    }

    private static bool Plain(string schema)
    {
        try
        {
            LeveeSchema.Identifier(schema, nameof(schema));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>An object a drain reads, how it's found, and what the role must hold of it.</summary>
    private sealed record Needed(string Name, string Found, string What, string Held);

    private static readonly (TablePrivileges Flag, string Name)[] Privileges =
        [(TablePrivileges.Select, "SELECT"), (TablePrivileges.Insert, "INSERT"), (TablePrivileges.Update, "UPDATE"), (TablePrivileges.Delete, "DELETE")];
}
