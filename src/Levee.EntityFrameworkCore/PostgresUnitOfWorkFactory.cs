using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// What `dotnet levee db schema --jobs` installs, Oxbow's defaults, by name: only to name the fix when the app doesn't register
/// Oxbow, never to leave them alone. A test holds it to Oxbow's own DDL.
/// </summary>
internal static class UnregisteredOxbow
{
    public static readonly string[] Tables =
    [
        "public.oxbow_job", "public.oxbow_leader", "public.oxbow_queue", "public.oxbow_migration", "public.oxbow_periodic_job",
        "public.oxbow_batch", "public.oxbow_rate_limit", "public.oxbow_job_step",
    ];
}

/// <summary>
/// Where a transaction resolves names: the isolation check holds for that target alone. The server is named by its address and
/// its start, since two clusters may share every name in it. Each part is its own, as quoted identifiers may hold any separator.
/// </summary>
internal sealed record IsolationTarget(string? Address, string? Port, string Started, string Database, string Role, string SearchPath);

/// <summary>
/// The targets a Host's isolation check passed, once per model and target: a table's policy comes with its migration, which runs
/// before the app does, and the same context type may reach another database or schema by its options. The Host's own, not
/// the process's: what it passed depends on what that Host registers (Oxbow's tables are left to the Host that registers it).
/// </summary>
internal sealed class IsolationChecked
{
    public System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), byte> Passed { get; } = new();

    /// <summary>
    /// Whether each installation declares parents, asked once: one declared while the Host runs is looked up statement by
    /// statement, unpinned, until the Host starts again.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(IsolationTarget, string), bool> Parents { get; } = new();

    /// <summary>Whether each installation holds a caller to its parent (0.0.1-alpha.6.6), asked once: one upgraded while the Host runs is held from its restart.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(IsolationTarget, string), bool> Holds { get; } = new();

    /// <summary>Whether each installation's runtime role may pin a member's transaction to their membership.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(IsolationTarget, string), bool> Members { get; } = new();

    /// <summary>Whether each installation's runtime role may pin a member to a parent's membership, and a partition's member to what it inherits (0.10.0).</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(IsolationTarget, string), bool> ParentMembers { get; } = new();

    /// <summary>
    /// The schema each table that keeps a sealed credential resolves to, once per model and target: the relation itself,
    /// which the search path finds, what a credential's encryption context names; and the columns a fill proves the platform's.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), SealedTables> SealedTables { get; } = new();
}

/// <summary>
/// The database found a caller held to a parent sent where its parent isn't (another's partition, one moved since, one with
/// none): answered <see cref="LeveeErrors.ParentElsewhere"/>, before anything was read.
/// </summary>
internal sealed class NotAMemberException() : Exception("The caller holds no membership of this transaction's partition.");

internal sealed class ParentElsewhereException() : Exception("The caller is held to a parent this transaction isn't under.");

/// <summary>
/// A call that fails its operation with a refusal of the caller's (its credential's ceiling), where the call answers no result to
/// carry it: answered as <see cref="Refusal"/>, the write rolled back.
/// </summary>
internal sealed class OperationRefusedException(Error refusal) : Exception(refusal.Message)
{
    public Error Refusal { get; } = refusal;
}

internal sealed class PostgresUnitOfWorkFactory<TContext>(TContext db, AmbientTransaction ambient, IOptions<OneContext> one,
    IEnumerable<OwnedRelations> owned, IsolationChecked isolated, IEnumerable<BilledActions> billed, TlsChecked tls,
    Microsoft.Extensions.Logging.ILoggerFactory? logs = null, OperationCatalog? catalog = null, JobEndsUsed? ending = null,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null,
    IEnumerable<OnceActions>? once = null, IEnumerable<OAuthGrantUse>? grants = null, IOAuthGrantLedger? grantLedger = null,
    IEnumerable<KeyedActions>? keyed = null, IVendorKeyring? keyring = null, CeilingChecked? ceilings = null,
    IEnumerable<IModuleCheck>? modules = null, ComposedModules? composed = null, IInvitationAcceptance? invited = null,
    IEnumerable<MeterDeclaration>? meters = null, IAuditCommitted? auditCommitted = null, IEnumerable<KeptActions>? kept = null,
    IKeptTokens? keptTokens = null) : IUnitOfWorkFactory
    where TContext : DbContext
{
    // Outside a host nothing validates on start: the first operation does.
    private readonly OneContext _one = one.Value;

    // A composed module's own SQL states, each answered as it declares: asked after every class core answers, so none takes one over.
    private readonly Lazy<IReadOnlyDictionary<string, Error>> _moduleStates = new(() => (composed?.All ?? []).OfType<ISchemaModule>()
        .SelectMany(m => m.Schema.States).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal));

    private readonly IReadOnlyList<string> _grantProviders = [.. (grants ?? []).Select(g => g.Provider).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Every relation the app's role reaches, as <c>reached</c>: each the model maps (<c>{0}</c>), each it's granted in a schema it
    /// may use but the tables of Levee's packages (<c>{1}</c>) and EF's history, and each a view among them reads.
    /// </summary>
    private const string Reached = """
        with recursive mapped as (
              select n, to_regclass(n)::oid as oid from unnest({0}) n
              union
              select c.oid::regclass::text, c.oid
              from pg_catalog.pg_class c
              join pg_catalog.pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f')
                and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%' and has_schema_privilege(s.oid, 'usage')
                and not (s.nspname || '.' || c.relname = any ({1})) and c.relname <> '__EFMigrationsHistory'
                and not exists (select 1 from pg_catalog.pg_depend e where e.classid = 'pg_catalog.pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (has_table_privilege(c.oid, 'select') or has_table_privilege(c.oid, 'insert')
                  or has_table_privilege(c.oid, 'update') or has_table_privilege(c.oid, 'delete')
                  or has_any_column_privilege(c.oid, 'select') or has_any_column_privilege(c.oid, 'insert')
                  or has_any_column_privilege(c.oid, 'update'))
            ), reached(oid) as (
              select oid from mapped where oid is not null
              union
              select d.refobjid
              from reached
              join pg_catalog.pg_rewrite w on w.ev_class = reached.oid
              join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_rewrite'::regclass and d.objid = w.oid
                and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid <> reached.oid
            )
        """;

    /// <summary>
    /// Row-level security holds everything the context reads and writes: a migration that forgot a policy, or a view that reads
    /// around one, would otherwise open its rows to every tenant, since the runtime role is granted every table.
    /// </summary>
    private async Task VerifyIsolationAsync(CancellationToken ct)
    {
        // Every relation the model reads or writes, however it's mapped (split, as a view, through the search path), every one
        // in any schema the runtime role may read or write at all (raw SQL reaches by name what the model doesn't map), and
        // every relation a view among them reads, down to the tables. The tables a Levee package installs (Oxbow's queue,
        // named one by one) and EF's migration history are their owners', not the app's.
        // Each is judged by what it is, not by how EF maps it:
        // - a table: forced row-level security and a policy;
        // - a view: security_invoker, or an owner row-level security holds (neither a superuser nor bypassing it);
        // - a materialized view or a foreign table: refused, since row-level security can't hold either.
        // One that doesn't resolve can't be judged, so it fails too.
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var model = db.Model.GetRelationalModel();
        var names = model.Tables.Select(t => (t.Schema, t.Name)).Concat(model.Views.Select(v => (v.Schema, v.Name)))
            .Select(r => r.Schema is { } schema ? $"{Quote(schema)}.{Quote(r.Name)}" : Quote(r.Name))
            .Distinct()
            .ToArray();
        // Row-level security binds neither a superuser nor a role that bypasses it, and a table's owner can switch it off: the
        // app's role is none of these, or every policy below holds nothing.
        var unbound = await db.Database.SqlQuery<string>($"""
            select current_user || case when r.rolsuper then ' is a superuser' else ' bypasses row-level security' end as "Value"
            from pg_catalog.pg_roles r where r.rolname = current_user and (r.rolsuper or r.rolbypassrls)
            union all
            select current_user || ' owns ' || c.oid::regclass::text
            from pg_catalog.pg_class c join pg_catalog.pg_namespace s on s.oid = c.relnamespace
            where c.relrowsecurity and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
              and pg_catalog.pg_has_role(c.relowner, 'member')
            """).ToListAsync(ct);
        if (unbound.Count > 0)
        {
            throw new InvalidOperationException(PostgresChecks.RoleUnbound.Format(string.Join("; ", unbound.Order(StringComparer.Ordinal))));
        }
        var theirs = owned.SelectMany(o => o.Names).ToArray();
        // Registered, Oxbow's tables are left to it however it names them; one that's open then is no unregistered Oxbow's.
        var unregistered = theirs.Length == 0 ? UnregisteredOxbow.Tables : [];
        var open = await db.Database.SqlQuery<Unprotected>(System.Runtime.CompilerServices.FormattableStringFactory.Create(Reached + """
            select n || ': doesn''t exist yet' as "Value", false as "Oxbow" from mapped where oid is null
            union all
            select c.oid::regclass::text || case c.relkind
                when 'v' then ': a view that reads with its owner''s rights, and its owner is a superuser or bypasses row-level security'
                when 'm' then ': a materialized view, which row-level security can''t hold'
                when 'f' then ': a foreign table, which row-level security can''t hold'
                else ': no forced row-level security with a policy' end,
              s.nspname || '.' || c.relname = any ({2})
            from reached
            join pg_catalog.pg_class c on c.oid = reached.oid
            join pg_catalog.pg_namespace s on s.oid = c.relnamespace
            left join pg_catalog.pg_roles r on r.oid = c.relowner
            where (c.relkind in ('r', 'p')
                and not (c.relrowsecurity and c.relforcerowsecurity and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = c.oid)))
              or (c.relkind = 'v'
                and not exists (select 1 from pg_catalog.pg_options_to_table(c.reloptions) o
                                where o.option_name = 'security_invoker' and o.option_value::boolean)
                and (r.rolsuper or r.rolbypassrls))
              or c.relkind in ('m', 'f')
            """, names, theirs, unregistered)).ToListAsync(ct);
        static string List(IEnumerable<Unprotected> relations) =>
            string.Join("; ", relations.Select(t => t.Value.Replace("\"", "", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var apps = open.Where(t => !t.Oxbow).ToArray();
        var oxbows = open.Where(t => t.Oxbow).ToArray();
        var refusals = new List<string>();
        if (apps.Length > 0)
        {
            refusals.Add(PostgresChecks.Unprotected.Format(List(apps)));
        }
        if (oxbows.Length > 0)
        {
            refusals.Add(PostgresChecks.OxbowUnregistered.Format(List(oxbows)));
        }
        if (apps.Length == 0)
        {
            refusals.AddRange(await ChildScopesAsync(ct));
            refusals.AddRange(await AggregatesUnheldAsync(ct));
            refusals.AddRange(await DeclaredIsolationUnheldAsync(ct));
            refusals.AddRange(await HoldersUnheldAsync(names, theirs, ct));
            refusals.AddRange(await KeysInexactAsync(names, theirs, ct));
        }
        // Before 0.15.0's upgrade, a membership's owner was counted through its partition respelled as the parent mapping's
        // column spells it: 01's last owner removable on the strength of 1's parent. Refused by every target, started or not.
        if (await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select to_regprocedure('{Schema}.levee_partition_key(text)') is not null as \"Value\"")).SingleAsync(ct))
        {
            refusals.Add(PostgresChecks.KeysNotInstalled.Format(Schema));
        }
        // What a package holds the role to on its own tables, asked on the role's own connection, in this transaction.
        foreach (var verify in owned.Select(o => o.Verify).OfType<Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction?, CancellationToken, Task<IReadOnlyList<string>>>>())
        {
            refusals.AddRange(await verify(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(), ct));
        }
        if (await BilledSendChecks.MissingAsync(db, billed, ct) is { } unrecordable)
        {
            refusals.Add(unrecordable);
        }
        if (await UsageReadChecks.MissingAsync(db, meters ?? [], ct) is { } unmetered)
        {
            refusals.Add(unmetered);
        }
        if (await OnceChecks.MissingAsync(db, once ?? [], ct) is { } unmarked)
        {
            refusals.Add(unmarked);
        }
        // Only where the secret is this database's: a test's keyring is fixed.
        // A kept action's key is made under the same secret, so a Host that keeps answers and keys nothing needs it as well.
        if (keyring is PostgresVendorKeyring && await VendorKeyStartChecks.MissingAsync(db,
                [.. keyed ?? [], .. (kept ?? []).Select(k => new KeyedActions(k.Provider, k.Actions))], ct) is { } unkeyed)
        {
            refusals.Add(unkeyed);
        }
        if (keptTokens is PostgresKeptTokens && await KeptTokenChecks.MissingAsync(db, kept ?? [], ct) is { } untokened)
        {
            refusals.Add(untokened);
        }
        // Only where the grants are this database's to keep: a test's in-memory ledger keeps them elsewhere.
        if (grantLedger is PostgresOAuthGrantLedger && await OAuthGrantStoreChecks.MissingAsync(db, grants ?? [], ct) is { } ungranted)
        {
            refusals.Add(ungranted);
        }
        if (await JobEndChecksAtStart.MissingAsync(db, [.. (ending?.Discarding ?? []).Order(StringComparer.Ordinal)], ct,
                [.. (ending?.Processes ?? []).Order(StringComparer.Ordinal)]) is { } unending)
        {
            refusals.Add(unending);
        }
        if (await ParentsReadableAsync(ct))
        {
            var unheld = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select p as \"Value\" from {Schema}.levee_scope_parents_problems() p")).ToListAsync(ct);
            if (unheld.Count > 0)
            {
                refusals.Add(PostgresChecks.ParentsUnheld.Format(string.Join("; ", unheld.Order(StringComparer.Ordinal))));
            }
        }
        if (await FeedsUnheldAsync(ct) is { Count: > 0 } feeds)
        {
            refusals.Add(FeedChecks.FeedUnheld.Format(string.Join("; ", feeds.Order(StringComparer.Ordinal))));
        }
        refusals.AddRange(await SearchesUnheldAsync(ct));
        foreach (var module in modules ?? [])
        {
            refusals.AddRange(await module.IsolationAsync(db, ct));
        }
        if (refusals.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", refusals));
        }
    }

    /// <summary>
    /// Each of Levee's policies that compares a key, on what the app's role reaches, compares it exactly (<see cref="LeveeSchema.Keyed"/>):
    /// one from before 0.15.0, or one changed since, would read a key spelled another way as the same.
    /// </summary>
    private async Task<List<string>> KeysInexactAsync(string[] names, string[] theirs, CancellationToken ct)
    {
        var keyed = await db.Database.SqlQuery<KeyedRelation>(System.Runtime.CompilerServices.FormattableStringFactory.Create(Reached + """
            select distinct c.oid::int8 as "Oid", c.oid::regclass::text as "Name" from reached
            join pg_catalog.pg_class c on c.oid = reached.oid
            where c.relkind in ('r', 'p') and not (c.oid = any (select r from unnest({2}) t, pg_catalog.to_regclass(t) r where r is not null))
              and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = c.oid and p.polname in ('levee_scope', 'levee_partition_read', 'levee_partition_write', 'levee_parent_read', 'levee_parent_write',
                  'levee_parent_member_write')
                -- Another installation's, reading its own schema's functions, is its own role's to hold, as Levee's grants leave it.
                and not exists (select 1 from pg_catalog.pg_depend d join pg_catalog.pg_proc f on f.oid = d.refobjid
                  where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass
                    and f.proname in ('levee_scope', 'levee_parent', 'levee_parent_writer', 'levee_platform') and f.pronamespace <> pg_catalog.to_regnamespace({3})))
            """, names, theirs, LeveeSchema.OwnPoliced(Schema), Schema)).ToListAsync(ct);
        var (inexact, unkeyed) = (new List<string>(), new List<string>());
        foreach (var relation in keyed.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var (loose, untyped) = await TableIsolation.KeysUnheldAsync(db, relation.Oid, relation.Name, ct);
            inexact.AddRange(loose.Select(p => $"{relation.Name.Replace("\"", "", StringComparison.Ordinal)} ({p})"));
            unkeyed.AddRange(untyped);
        }
        return [.. inexact.Count == 0 ? [] : new[] { PostgresChecks.KeysInexact.Format(string.Join("; ", inexact)) },
            .. unkeyed.Count == 0 ? [] : new[] { PostgresChecks.KeyColumnNotAKey.Format(string.Join("; ", unkeyed)) }];
    }

    /// <summary>
    /// Each mapped aggregate's tables with Levee's triggers as <see cref="LeveeSchema.HoldAggregates"/> makes them, from the
    /// model: on, Levee's function, at their time and for their events, with the transition tables and the columns the model
    /// maps now. A trigger of that name that's off, or says otherwise, holds nothing.
    /// </summary>
    private async Task<List<string>> AggregatesUnheldAsync(CancellationToken ct)
    {
        var unheld = new List<string>();
        foreach (var hold in LeveeSchema.Holds(db.Model))
        {
            var (function, _, type, old, @new) = hold.Kind;
            var found = await db.Database.SqlQuery<HeldTrigger>(System.Runtime.CompilerServices.FormattableStringFactory.Create($$"""
                select t.tgenabled::text as "Enabled", t.tgfoid = coalesce(to_regprocedure('{{Schema}}.{{function}}()'), 0) as "Levees",
                  t.tgtype::int as "Type", t.tgoldtable::text as "Old", t.tgnewtable::text as "New", t.tgargs as "Arguments",
                  t.tgqual is null and t.tgattr::text = '' as "Plain"
                from pg_catalog.pg_trigger t where t.tgrelid = to_regclass({0}) and t.tgname = {1}
                """, hold.Relation, hold.Trigger)).ToListAsync(ct);
            var arguments = found is [var one] ? System.Text.Encoding.UTF8.GetString(one.Arguments).Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
            if (found is not [{ Enabled: "O" or "A", Levees: true, Plain: true } trigger] || trigger.Type != type || trigger.Old != old || trigger.New != @new
                || !arguments.SequenceEqual(hold.Arguments, StringComparer.Ordinal))
            {
                unheld.Add($"{hold.Relation.Replace("\"", "", StringComparison.Ordinal)} ({hold.Trigger})");
            }
        }
        var named = Schema != "public";
        return unheld.Count == 0 ? [] : [AggregateChecks.AggregateUnheld.Format(string.Join(", ", unheld), db.GetType().Name,
            named ? $"\"{Schema}\"" : "", named ? $" <app-role> --schema {Schema}" : "")];
    }

    private sealed record HeldTrigger(string Enabled, bool Levees, int Type, string? Old, string? New, byte[] Arguments, bool Plain);

    /// <summary>
    /// Each feed's table with what <see cref="LeveeSchema.Feed"/> made: an insert's transaction set by Levee's trigger, enabled
    /// as origin or always (a replica's fires in no ordinary session), before every row, and an update of it or the key refused, so no row lands behind a cursor already handed out.
    /// </summary>
    private async Task<List<string>> FeedsUnheldAsync(CancellationToken ct)
    {
        var unheld = new List<string>();
        foreach (var feed in db.Model.GetEntityTypes().Where(e => e.FindAnnotation(Feeds.Annotation) is not null))
        {
            var relation = AuditedAggregate.RelationOf(feed);
            var key = feed.FindPrimaryKey()!.Properties[0].GetColumnName(TableOf(feed))!;
            unheld.AddRange(await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create($$"""
                with t as (select to_regclass({0}) as rel)
                select {2} || ': no {{Feeds.Column}} xid8 not null' as "Value" from t
                where not exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = t.rel and a.attname = '{{Feeds.Column}}'
                                  and a.atttypid = 'xid8'::regtype and a.attnotnull and not a.attisdropped)
                union all
                select {2} || ': no levee_feed_insert trigger firing before each insert' from t
                where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = t.rel and g.tgenabled in ('O', 'A') and g.tgtype = 7
                                  and g.tgfoid = to_regprocedure('{{Schema}}.levee_feed_insert()'))
                union all
                select {2} || ': no levee_feed_kept trigger firing before each update of {{Feeds.Column}} and ' || {1} from t
                where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = t.rel and g.tgenabled in ('O', 'A') and g.tgtype = 19
                                  and g.tgfoid = to_regprocedure('{{Schema}}.levee_feed_kept()')
                                  and g.tgattr::int2[] @> array(select a.attnum from pg_catalog.pg_attribute a
                                                                where a.attrelid = t.rel and a.attname in ('{{Feeds.Column}}', {1})))
                """, relation, key, relation.Replace("\"", "", StringComparison.Ordinal))).ToListAsync(ct));
        }
        return unheld;
    }

    /// <summary>
    /// Each table the model declares searched with its search as declared, ready, under the isolation it was installed under and
    /// kept by its triggers, and the role able to run it; and no table the model maps searched without its declaring it. Asked of Levee's
    /// own function only once the role may run it, so a missing grant is named rather than failing the check's transaction.
    /// </summary>
    private async Task<List<string>> SearchesUnheldAsync(CancellationToken ct)
    {
        var declared = Searches.Of(db.Model).Select(s => $"{AuditedAggregate.RelationOf((Microsoft.EntityFrameworkCore.Metadata.IEntityType)s.Type)}|{s.Definition}").ToArray();
        var reach = await db.Database.SqlQuery<SearchReach>(System.Runtime.CompilerServices.FormattableStringFactory.Create($"""
            select to_regprocedure('{Schema}.levee_search_problems(text[], text[])') is not null as "Installed",
              to_regprocedure('{Schema}.levee_search(regclass, text, integer, text)') is not null as "Current",
              coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_search_problems(text[], text[])'), 'execute')
                and has_function_privilege(to_regprocedure('{Schema}.levee_search(regclass, text, integer, text)'), 'execute'), false) as "Granted"
            """)).SingleAsync(ct);
        if (!reach.Installed)
        {
            return declared.Length == 0 ? [] : [SearchChecks.SearchUnheld.Format(string.Join("; ", declared.Select(d => $"{d.Split('|')[0].Replace("\"", "", StringComparison.Ordinal)}: no search installed")))];
        }
        // An earlier build's search, which this release's Host can't call: installed again by the migration, not granted.
        if (!reach.Current)
        {
            return declared.Length == 0 ? [] : [SearchChecks.SearchUnheld.Format(string.Join("; ", declared.Select(d => $"{d.Split('|')[0].Replace("\"", "", StringComparison.Ordinal)}: installed by an earlier build of Levee")))];
        }
        if (!reach.Granted)
        {
            return [SearchChecks.SearchUngranted.Format(Schema)];
        }
        var problems = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select p as \"Value\" from {Schema}.levee_search_problems({{0}}, {{1}}) p",
            new object[] { declared, Searches.Unsearched(db.Model).ToArray() })).ToListAsync(ct);
        return problems.Count == 0 ? [] : [SearchChecks.SearchUnheld.Format(string.Join("; ", problems.Select(p => p.Replace("\"", "", StringComparison.Ordinal)).Order(StringComparer.Ordinal)))];
    }

    private sealed record SearchReach(bool Installed, bool Current, bool Granted);

    private string Schema => db.LeveeSchemaName();

    // An installation from before 0.0.1-alpha.6.3 has no parents, and its role nothing to ask about them.
    private async Task<bool> ParentsReadableAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_scope_parents_declared()'), 'execute'), false) as \"Value\"")).SingleAsync(ct);

    /// <summary>
    /// Pins the transaction's parent where the installation declares parents, after its scope is set: its admission and its
    /// handler then read one parent's rows even if a move commits between them.
    /// </summary>
    private async Task PinParentAsync(IsolationTarget target, CancellationToken ct)
    {
        var installation = (target, Schema);
        if (!isolated.Parents.TryGetValue(installation, out var declared))
        {
            declared = await ParentsReadableAsync(ct)
                && await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    $"select {Schema}.levee_scope_parents_declared() as \"Value\"")).SingleAsync(ct);
            isolated.Parents.TryAdd(installation, declared);
        }
        if (declared)
        {
            await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select set_config('levee.parent', {Schema}.levee_scope_parent_pin(), true) as \"Value\"")).SingleAsync(ct);
        }
    }

    private Task<bool> HoldsParentsAsync(CancellationToken ct) =>
        db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create($"""
            select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_scope_parent_hold(text)'), 'execute')
              and has_function_privilege(to_regprocedure('{Schema}.levee_scope_parent_pin_level(text)'), 'execute')
              and has_function_privilege(to_regprocedure('{Schema}.levee_partition_claim(text, text)'), 'execute')
              and has_function_privilege(to_regprocedure('{Schema}.levee_partition_route(text)'), 'execute'), false) as "Value"
            """)).SingleAsync(ct);

    /// <summary>
    /// Holds the transaction to the parent its caller is held to, before anything reads, or refuses it: a partition's to a
    /// partition under that parent, its mapping row held for share in a write so a move waits for its commit; a read at
    /// the parent's level to that parent. An installation that can't hold it fails the operation, never runs it unheld.
    /// </summary>
    private async Task HoldAsync(IsolationTarget target, string function, string parent, Principal principal, WorkScope scope, CancellationToken ct)
    {
        var installation = (target, Schema);
        if (!isolated.Holds.TryGetValue(installation, out var holds))
        {
            holds = await HoldsParentsAsync(ct);
            isolated.Holds.TryAdd(installation, holds);
        }
        if (!holds)
        {
            throw new InvalidOperationException(PostgresChecks.ParentHoldNotInstalled.Format(scope.Key is { } key ? $"Work in {key}" : $"A read at {parent}'s level", principal.GetType().Name, Schema));
        }
        if (!await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select {Schema}.{function}({{0}}) as \"Value\"", parent)).SingleAsync(ct))
        {
            throw new ParentElsewhereException();
        }
    }

    /// <summary>
    /// Pins a member's transaction to their membership of its partition before anything reads, answering their roles there and
    /// those their parent's membership gives, or refuses it: a write holds the membership's rows, and the partition's mapping
    /// row, for share, so a revoke, a change of roles or a move waits for its commit, and pins the parent too. An installation
    /// that can't pin one fails the operation, never runs it unheld.
    /// </summary>
    private async Task<PinnedRoles> PinMemberAsync(IsolationTarget target, WorkScope scope, Principal principal,
        bool joining, CancellationToken ct)
    {
        var installation = (target, Schema);
        if (!isolated.Members.TryGetValue(installation, out var pins))
        {
            pins = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_membership_pin_inherited()'), 'execute'), false) as \"Value\"")).SingleAsync(ct);
            isolated.Members.TryAdd(installation, pins);
        }
        if (!pins)
        {
            throw new InvalidOperationException(PostgresChecks.MembershipNotInstalled.Format(scope.Key, principal.GetType().Name, Schema));
        }
        var pinned = await PinnedAsync(ct);
        // A person's joining write that finds no membership joins next, before anything reads.
        return pinned.Member || joining ? pinned : throw new NotAMemberException();
    }

    /// <summary>
    /// Holds a partition's transaction, its member pinned already, to the parent a member's consent there is at: the partition's
    /// parent as the pin found it (its mapping row held for share in a write) is that parent, and the member's own membership
    /// of it is what the pin found there (its row held likewise), never their membership of the partition alone.
    /// </summary>
    private async Task HeldUnderAsync(string consentedAt, PinnedRoles pinned, CancellationToken ct)
    {
        var parent = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            "select coalesce(current_setting('levee.parent', true), '') as \"Value\"")).SingleAsync(ct);
        if (parent != LeveeSchema.PinnedParent + consentedAt)
        {
            throw new ParentElsewhereException();
        }
        if (pinned.ParentDeclared is null)
        {
            throw new NotAMemberException();
        }
    }

    private async Task<PinnedRoles> PinnedAsync(CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<PinRow>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select o_roles as \"Roles\", o_parent_roles as \"ParentRoles\", o_tenant_roles as \"Tenant\", o_parent_tenant_roles as \"ParentTenant\", o_tenant_access as \"Access\" from {Schema}.levee_membership_pin_inherited()")).SingleAsync(ct);
        return new(row.Roles, row.Tenant, row.ParentRoles, row.ParentTenant, row.Access);
    }

    // Only a yes is kept: one upgraded while the Host runs holds a parent's members from its next transaction.
    private async Task<bool> InheritsAsync((IsolationTarget, string) installation, CancellationToken ct)
    {
        if (isolated.ParentMembers.ContainsKey(installation))
        {
            return true;
        }
        var inherits = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_parent_membership_pin(text)'), 'execute'), false) as \"Value\"")).SingleAsync(ct);
        if (inherits)
        {
            isolated.ParentMembers.TryAdd(installation, true);
        }
        return inherits;
    }

    /// <summary>
    /// Pins a member's transaction at a parent's level to their membership of that parent before anything reads, answering
    /// their roles there, or refuses it: a write takes the parent's turn first, then holds the membership's row for share.
    /// </summary>
    private async Task<PinnedRoles> PinParentMemberAsync(IsolationTarget target, string parent, Principal principal, bool joining, CancellationToken ct)
    {
        if (!await InheritsAsync((target, Schema), ct))
        {
            throw new InvalidOperationException(PostgresChecks.ParentMembershipNotInstalled.Format(parent, principal.GetType().Name, Schema));
        }
        var pinned = await ParentPinnedAsync(parent, ct);
        return pinned.Member || joining ? pinned : throw new NotAMemberException();
    }

    private async Task<PinnedRoles> ParentPinnedAsync(string parent, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<PinRow>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select o_roles as \"Roles\", null::text[] as \"ParentRoles\", o_tenant_roles as \"Tenant\", array[]::uuid[] as \"ParentTenant\", o_tenant_access as \"Access\" from {Schema}.levee_parent_membership_pin({{0}})", parent)).SingleAsync(ct);
        return new(row.Roles, row.Tenant, null, [], row.Access);
    }

    private sealed class PinRow
    {
        public string[]? Roles { get; init; }
        public string[]? ParentRoles { get; init; }
        public Guid[] Tenant { get; init; } = [];
        public Guid[] ParentTenant { get; init; } = [];
        public string[] Access { get; init; } = [];
    }

    /// <summary>
    /// Joins a person to the transaction's partition before anything reads, after its turn, pinning the transaction to the
    /// membership it makes; or, a member already, keeps their roles (and the invitations to them are accepted). What they hold
    /// once it's joined is pinned again, so the call holds exactly what its next would.
    /// </summary>
    private async Task<(PinnedRoles Roles, Joined Joined)> JoinAsync(JoinRequest join, PinnedRoles pinned, CancellationToken ct, string? parent = null)
    {
        if (join.Kind == Join.Found && pinned.Declared is not null)
        {
            return (pinned, Joined.AlreadyMember);
        }
        bool joined;
        if (join.Kind == Join.Found && parent is null)
        {
            joined = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select o_joined as \"Value\" from {Schema}.levee_membership_found({{0}})", join.Top)).SingleAsync(ct);
        }
        else
        {
            joined = invited is not null ? await invited.AcceptAsync(db, join, parent, ct)
                : throw new InvalidOperationException(UncomposedInvitations.Uncomposed.Format(AmbientOperation.Current?.Descriptor.Name ?? "An operation",
                    "joins its caller by an invitation (Joins = Join.Invited)"));
        }
        return (parent is null ? await PinnedAsync(ct) : await ParentPinnedAsync(parent, ct), joined ? Joined.Joined : Joined.AlreadyMember);
    }


    private sealed record Unprotected(string Value, bool Oxbow);

    private sealed record KeyedRelation(long Oid, string Name);

    /// <summary>
    /// How row-level security holds a table, policy by policy: whether it's the root's, the names of the table's own columns each
    /// reads, and each predicate as Postgres stores it, a tree in which a column is its number in the table (<see cref="PolicyTree"/>).
    /// </summary>
    private sealed record Policy(bool Root, string Name, string Command, bool Permissive, string Roles, string[] Columns, string? Using, string? Check);

    /// <summary>A key from a child table to its root's, column to column, by their names and their numbers.</summary>
    private sealed record Reference(string[] Child, string[] Root, int[] ChildNumbers, int[] RootNumbers, bool Valid, long[] Operators, string Name,
        string Definition, string Index);

    /// <summary>A column of a table, its type as Postgres prints it.</summary>
    private sealed record TypedColumn(string Name, string Type);

    /// <summary>An operator by its oid, and its name.</summary>
    private sealed record NamedOperator(long Oid, string Name);

    /// <summary>
    /// Each child table held as its root is: its own policies the root's, over its own copy of the root's scope, and a key
    /// to the root over both, so no child of one scope sits under a root of another, and a root that loads loads every row
    /// it holds. The root's table is checked already; what this compares is the child's against it.
    /// </summary>
    private async Task<List<string>> ChildScopesAsync(CancellationToken ct)
    {
        var refusals = new List<string>();
        foreach (var root in db.Model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            foreach (var part in AggregateLanguage.Of(db.Model).PartsOf(root))
            {
                var (rootTable, childTable) = (AuditedAggregate.RelationOf(root), AuditedAggregate.RelationOf(part.Type));
                // Both tables' in one statement, one snapshot: read apart, an upgrade moving both could commit between the two.
                var policies = await db.Database.SqlQuery<Policy>($"""
                    select p.polrelid = to_regclass({rootTable}) as "Root", p.polname::text as "Name", p.polcmd::text as "Command", p.polpermissive as "Permissive",
                      array_to_string(array(select r::regrole::text from unnest(p.polroles) r order by 1), ',') as "Roles",
                      array(select distinct a.attname::text from pg_catalog.pg_depend d
                            join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = d.refobjsubid
                            where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass
                              and d.refobjid = p.polrelid and d.refobjsubid > 0 order by 1) as "Columns",
                      p.polqual::text as "Using", p.polwithcheck::text as "Check"
                    from pg_catalog.pg_policy p where p.polrelid in (to_regclass({rootTable}), to_regclass({childTable}))
                    """).ToListAsync(ct);
                var (rootPolicies, childPolicies) = (policies.Where(p => p.Root).ToList(), policies.Where(p => !p.Root).ToList());
                var references = await db.Database.SqlQuery<Reference>($"""
                    select array(select a.attname::text from unnest(c.conkey) with ordinality k(n, i)
                                 join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n order by k.i) as "Child",
                      array(select a.attname::text from unnest(c.confkey) with ordinality k(n, i)
                            join pg_catalog.pg_attribute a on a.attrelid = c.confrelid and a.attnum = k.n order by k.i) as "Root",
                      c.conkey::int4[] as "ChildNumbers", c.confkey::int4[] as "RootNumbers",
                      -- A key not validated proves nothing of the rows before it, and one over a null column holds no row at all.
                      c.convalidated and not exists (select 1 from unnest(c.conkey) k(n)
                        join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n where not a.attnotnull) as "Valid",
                      -- What the key compares each pair with: an operator of the app's (a case-blind one) takes two spellings as one.
                      array(select o::int8 from unnest(c.conpfeqop) o) as "Operators",
                      c.conname::text as "Name", pg_catalog.pg_get_constraintdef(c.oid) as "Definition", pg_catalog.pg_get_indexdef(c.conindid) as "Index"
                    from pg_catalog.pg_constraint c
                    where c.contype = 'f' and c.conrelid = to_regclass({childTable}) and c.confrelid = to_regclass({rootTable})
                    """).ToListAsync(ct);
                var childTableName = TableOf(part.Type);
                var rootTableName = TableOf(root);
                var pairs = part.Parent.Properties.Zip(part.Parent.PrincipalKey.Properties,
                    (c, r) => (Child: c.GetColumnName(childTableName)!, Root: r.GetColumnName(rootTableName)!)).ToList();
                var scope = rootPolicies.SelectMany(p => p.Columns).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                var held = references.FirstOrDefault(r => r.Valid && pairs.All(p => Paired(r, p.Child, p.Root)) && scope.All(c => r.Root.Contains(c, StringComparer.Ordinal)));
                var example = scope.FirstOrDefault() ?? "tenant";
                object[] found = [childTableName.Name, root.ClrType.Name, part.Navigation.Name, rootTableName.Name, part.Type.ClrType.Name, example,
                    pairs[0].Child, pairs[0].Root, string.Join(", ", scope)];
                if (scope.Count > 0 && held is null)
                {
                    refusals.Add(PostgresChecks.ChildUnkeyed.Format(found));
                    continue;
                }
                // The key compares the scopes as their columns do: under a collation that takes two spellings as one, or a type
                // whose equality isn't its text's, it holds a child under a root the policies put in another scope.
                if (held is not null && scope.Count > 0)
                {
                    var ordinals = scope.Select(r => Array.IndexOf(held.Root, r)).ToArray();
                    var looseSql = """
                        select a.attrelid::regclass::text || '.' || a.attname || ' ' || pg_catalog.format_type(a.atttypid, a.atttypmod)
                          || coalesce(' collate ' || c.collname, '') as "Value"
                        from pg_catalog.pg_attribute a left join pg_catalog.pg_collation c on c.oid = a.attcollation
                        where ((a.attrelid = to_regclass({0}) and a.attname = any ({1}))
                            or (a.attrelid = to_regclass({2}) and a.attname = any ({3})))
                          and (a.atttypid not in (key_types) or not coalesce(c.collisdeterministic, true))
                        """.Replace("key_types", LeveeSchema.KeyTypeList, StringComparison.Ordinal);
                    var loose = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                        looseSql, rootTable, scope.ToArray(), childTable, ordinals.Select(i => held.Child[i]).ToArray())).ToListAsync(ct);
                    if (loose.Count > 0)
                    {
                        refusals.Add(PostgresChecks.ChildScopeLoose.Format(childTableName.Name, root.ClrType.Name, part.Navigation.Name, rootTableName.Name,
                            string.Join(", ", loose.Order(StringComparer.Ordinal)).Replace("\"", "", StringComparison.Ordinal), part.Type.ClrType.Name));
                        continue;
                    }
                    // Only the scope's own pairs: the root's id compared by an equality of the app's holds no child in another scope.
                    var compared = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create("""
                        select o.oid::regoperator::text as "Value" from pg_catalog.pg_operator o
                        where o.oid = any ({0}) and o.oprnamespace <> 'pg_catalog'::regnamespace
                        """, ordinals.Select(i => held.Operators[i]).ToArray())).ToListAsync(ct);
                    if (compared.Count > 0)
                    {
                        refusals.Add(PostgresChecks.ChildScopeCompared.Format(childTableName.Name, root.ClrType.Name, part.Navigation.Name, rootTableName.Name,
                            string.Join(", ", compared.Order(StringComparer.Ordinal)), part.Type.ClrType.Name, held.Name, held.Index, held.Definition));
                        continue;
                    }
                }
                // The child's policies, its key's columns read as the root's: the same as Postgres stores them, or a root could load
                // what its child table hides.
                var roots = rootPolicies.Select(p => p with { Using = PolicyTree.Renumbered(p.Using), Check = PolicyTree.Renumbered(p.Check) }).ToList();
                if (SameAll(roots, childPolicies, held, Mapped, (a, b) => a.Using == b.Using && a.Check == b.Check))
                {
                    continue;
                }
                var typed = await TypedApartAsync(rootTable, childTable, roots, childPolicies, held, ct);
                refusals.Add(typed is { } apart
                    ? PostgresChecks.ChildPoliciesTyped.Format(childTableName.Name, root.ClrType.Name, part.Navigation.Name, rootTableName.Name,
                        string.Join(", ", apart.Policies), string.Join("; ", apart.Columns.Select(t => t.Described)), string.Join(", ", apart.Columns.Select(t => t.Moved)))
                    : scope.Count > 0 ? PostgresChecks.ChildPolicies.Format(found) : PostgresChecks.ChildNotShared.Format(found));
            }
        }
        return refusals;
    }

    private static Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier TableOf(Microsoft.EntityFrameworkCore.Metadata.IEntityType type) =>
        Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());

    private static bool Paired(Reference reference, string child, string root) =>
        reference.Child.Select((c, i) => (c, r: reference.Root[i])).Any(p => p.c == child && p.r == root);

    /// <summary>
    /// Where the child's policies pair with the root's, name, command, roles and columns, and each pair that Postgres stores apart
    /// is the same read with no column's type and each operator by its name, over columns of other types: what's apart is what
    /// each type's operator or cast reads (pg_typeof, a comparison with a number). Those policies, how each column is typed on
    /// both, and the clause moving the child's to the root's; null for any other difference, which the refusal can't put down
    /// to types.
    /// </summary>
    private async Task<(List<string> Policies, List<(string Described, string Moved)> Columns)?> TypedApartAsync(string rootTable, string childTable,
        List<Policy> roots, List<Policy> children, Reference? held, CancellationToken ct)
    {
        if (roots.Count != children.Count)
        {
            return null;
        }
        var trees = roots.Concat(children).SelectMany(p => new[] { p.Using, p.Check }).ToList();
        var operators = (await db.Database.SqlQuery<NamedOperator>($"""
            select o.oid::int8 as "Oid", o.oprname::text as "Name" from pg_catalog.pg_operator o
            where o.oid = any ({trees.SelectMany(PolicyTree.Operators).Distinct().ToArray()})
            """).ToListAsync(ct)).ToDictionary(o => o.Oid, o => o.Name);
        var pairs = new List<(Policy Root, Policy Child)>();
        foreach (var root in roots)
        {
            if (children.FirstOrDefault(c => c.Name == root.Name && c.Command == root.Command && c.Permissive == root.Permissive && c.Roles == root.Roles
                    && Keyed(c, held).SequenceEqual(root.Columns, StringComparer.Ordinal)) is not { } child)
            {
                return null;
            }
            if (Mapped(child, held) is var mapped && (mapped.Using != root.Using || mapped.Check != root.Check))
            {
                if (PolicyTree.TypeBlind(mapped.Using, operators) != PolicyTree.TypeBlind(root.Using, operators)
                    || PolicyTree.TypeBlind(mapped.Check, operators) != PolicyTree.TypeBlind(root.Check, operators))
                {
                    return null;
                }
                pairs.Add((root, child));
            }
        }
        var read = pairs.SelectMany(p => p.Child.Columns).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(c => (Child: c, Root: held?.Child.Zip(held.Root).FirstOrDefault(p => p.First == c).Second ?? c)).ToList();
        async Task<Dictionary<string, string>> TypesAsync(string relation, string[] columns) =>
            (await db.Database.SqlQuery<TypedColumn>($"""
                select a.attname::text as "Name", pg_catalog.format_type(a.atttypid, a.atttypmod) as "Type" from pg_catalog.pg_attribute a
                where a.attrelid = to_regclass({relation}) and a.attname = any ({columns}) and a.attnum > 0 and not a.attisdropped
                """).ToListAsync(ct)).ToDictionary(c => c.Name, c => c.Type, StringComparer.Ordinal);
        var (rootTypes, childTypes) = (await TypesAsync(rootTable, [.. read.Select(c => c.Root)]), await TypesAsync(childTable, [.. read.Select(c => c.Child)]));
        List<(string Described, string Moved)> apart = [.. read.Where(c => rootTypes.TryGetValue(c.Root, out var r) && childTypes.TryGetValue(c.Child, out var t) && r != t)
            .Select(c => ($"its {c.Child} is {childTypes[c.Child]} where the root's {c.Root} is {rootTypes[c.Root]}",
                $"alter column {Identifiers.Quote(c.Child)} type {rootTypes[c.Root]}"))];
        return apart.Count == 0 ? null : ([.. pairs.Select(p => p.Root.Name).Order(StringComparer.Ordinal)], apart);
    }

    /// <summary>
    /// Each root policy has its child's, read under <paramref name="held"/> by <paramref name="map"/>: the same name, command,
    /// roles and columns, and the same predicates by <paramref name="predicates"/>. Each column a child's policy reads is one
    /// of its key's to the root, so it's the root's scope by the key, never a column of the child's own that only shares the
    /// root's name (a root whose scope is its id, a child on its own id).
    /// </summary>
    private static bool SameAll(List<Policy> roots, List<Policy> children, Reference? held, Func<Policy, Reference?, Policy> map,
        Func<Policy, Policy, bool> predicates)
    {
        if (children.Count != roots.Count || (held is not null && !children.All(p => p.Columns.All(c => held.Child.Contains(c, StringComparer.Ordinal)))))
        {
            return false;
        }
        var mapped = children.Select(p => map(p, held)).ToList();
        return roots.All(r => mapped.Any(c => r.Name == c.Name && r.Command == c.Command && r.Permissive == c.Permissive && r.Roles == c.Roles
            && r.Columns.SequenceEqual(c.Columns, StringComparer.Ordinal) && predicates(r, c)));
    }

    /// <summary>
    /// A child's policy with each column of its key to the root read as the root's column it's keyed to, by number in its
    /// tree. A column the key repeats is read as the first root column it's keyed to: the key holds it equal to each.
    /// </summary>
    private static Policy Mapped(Policy policy, Reference? held)
    {
        // With no key, no column of the child's is the root's.
        var numbers = held is null ? new Dictionary<int, int>()
            : held.ChildNumbers.Zip(held.RootNumbers).DistinctBy(p => p.First).ToDictionary(p => p.First, p => p.Second);
        return policy with
        {
            Columns = Keyed(policy, held), Using = PolicyTree.Renumbered(policy.Using, numbers), Check = PolicyTree.Renumbered(policy.Check, numbers),
        };
    }

    private static string[] Keyed(Policy policy, Reference? held) => held is null ? policy.Columns
        : [.. policy.Columns.Select(c => held.Child.Zip(held.Root).FirstOrDefault(p => p.First == c).Second ?? c).Order(StringComparer.Ordinal)];

    private void Verify()
    {
        if (OneContextValidation.Unfit(db) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
    }

    public Error? Classify(Exception exception, ScopeLevel level = ScopeLevel.Partition)
    {
        // The caller's cancellation is the dispatcher's to answer (Npgsql wraps the server's 57014 in it), never the store's.
        if (exception is OperationCanceledException)
        {
            return null;
        }
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case PostgresException pg:
                    return pg.SqlState switch
                    {
                        PostgresErrorCodes.ReadOnlySqlTransaction => Error.Forbidden(LeveeErrors.UndeclaredWrite, "It tried to write, but its contract declares only reads."),
                        PostgresErrorCodes.UniqueViolation => Error.Conflict(LeveeErrors.Conflict, $"That already exists ({pg.ConstraintName})."),
                        LeveeSchema.AggregateStaleState => Error.Conflict(LeveeErrors.Stale, "The aggregate changed since its caller read it."),
                        LeveeSchema.LastOwnerState => Error.Conflict(LeveeErrors.LastOwner, "It would leave no one here holding the top role: it takes "
                            + "that role from its last holder (revoking them, or granting them a lesser one), or grants a lesser one where no one "
                            + "holds it yet. Fix: grant someone the top role first, in this write or before it."),
                        LeveeSchema.TakenState => Error.Conflict(LeveeErrors.Taken, "The partition has its members already, or was written in."),
                        LeveeSchema.PartitionEndedState => PartitionEnded(),
                        LeveeSchema.AccountEndedState => Error.Conflict(LeveeErrors.AccountEnded, "The subject's account was ended: no membership is made for it again."),
                        LeveeSchema.RoleUnknownState => Error.Validation(LeveeErrors.RoleUnknown, "A role a tenant defined isn't one defined where it was asked for: "
                            + "not homed at the partition or at its parent (or, at a parent, not the parent's), or since removed. Fix: name a role ITenantRoles.ListAsync lists there; "
                            + "an invitation naming one is refreshed with roles that are, or revoked."),
                        LeveeSchema.ParentMovedState => Error.Forbidden(LeveeErrors.ScopeViolation, "It made, moved or removed a partition in a write that isn't the "
                            + "platform's: a member's at its parent's level changes a partition's other columns alone. Fix: make, move or remove it from a platform write (Platform = true)."),
                        PostgresErrorCodes.InsufficientPrivilege when RowSecurityRefused(pg) => Error.Forbidden(LeveeErrors.ScopeViolation, level == ScopeLevel.Parent
                            // Refused by a row's policy before the parents' trigger, which carries the fix, ever sees the statement.
                            ? "It tried to write outside its scope: at its parent's level, a member writes only the rows of the parent its membership pins, "
                                + "in tables opened to its members, and never makes, moves or removes a partition. Fix: make, move or remove a partition from a "
                                + "platform write (Platform = true), and open a parent's own table to its members where the app migrates, "
                                + "migrationBuilder.EnableScopeParentWrites(\"<your_table>\", \"<your_parent_column>\")."
                            : "It tried to write outside its scope."),
                        // Any other integrity rule, or a trigger's refusal, at a statement or at COMMIT (deferred): not transient.
                        _ when pg.SqlState.StartsWith("23", StringComparison.Ordinal) || pg.SqlState == PostgresErrorCodes.RaiseException =>
                            Error.Conflict(LeveeErrors.ConstraintViolation, $"The database refused it ({pg.ConstraintName ?? pg.MessageText})."),
                        LeveeSchema.SearchInputState => Error.Validation(LeveeErrors.InvalidInput, pg.MessageText),
                        LeveeSchema.SearchFillingState => Error.Unavailable(LeveeErrors.StoreUnavailable, "The search is still being built; try again."),
                        // A value its column's type refuses, such as a scope key that isn't the policy's uuid. The rest of class 22
                        // (division by zero, a bad regex) is the SQL's own bug.
                        "22P02" or "22003" or "22001" or "22007" or "22008" or "22021" or "22P05" =>
                            Error.Validation(LeveeErrors.InvalidValue, $"The database refused a value: {pg.MessageText}."),
                        PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable =>
                            Error.Unavailable(LeveeErrors.Contention, "It collided with another change; try again."),
                        _ when pg.IsTransient => Error.Unavailable(LeveeErrors.StoreUnavailable, "The database is busy; try again."),
                        // The server stopped it (an operator's cancel, a statement timeout, a shutdown, a session ended by an
                        // administrator), at a statement or at COMMIT: nothing of the request was wrong, so a repeat may help.
                        _ when pg.SqlState.StartsWith("57", StringComparison.Ordinal) =>
                            Error.Unavailable(LeveeErrors.StoreUnavailable, "The database stopped it; try again."),
                        _ when _moduleStates.Value.TryGetValue(pg.SqlState, out var declared) => declared,
                        _ => null,
                    };
                case NotAMemberException:
                    return Error.Forbidden(LeveeErrors.NotAMember, "The caller isn't a member here.");
                case ParentElsewhereException:
                    return Error.Forbidden(LeveeErrors.ParentElsewhere, "The caller is held to a parent this isn't under.");
                case OperationRefusedException refused:
                    return refused.Refusal;
                case DbUpdateConcurrencyException:
                    return Error.Conflict(LeveeErrors.Stale, "There was no row to change: another write changed it first, or it isn't this scope's.");
                // Npgsql's own timeouts come wrapped in it; a bare timeout is the handler's dependency's, not the store's.
                case NpgsqlException { IsTransient: true }:
                    return Error.Unavailable(LeveeErrors.StoreUnavailable, "The database couldn't be reached; try again.");
            }
        }
        return null;
    }

    private static Error PartitionEnded() => Error.Forbidden(LeveeErrors.PartitionEnded, "The partition was ended: nothing in it is read or written.");

    /// <summary>
    /// A row a policy refused: the executor's check of a written row (an insert's or update's WITH CHECK, an upsert's conflicting
    /// row its USING hides), told by the routine that raised it, which no server translates, never by its text. Any other 42501
    /// (an EXECUTE never granted, a refusal of Levee's own functions), or one whose server named no routine, isn't the caller's scope.
    /// </summary>
    internal static bool RowSecurityRefused(PostgresException pg) => pg.Routine == "ExecWithCheckOptions";

    /// <summary>
    /// Sets the transaction's scope, and who it runs as (the caller a job it enqueues may name: Levee.Oxbow's insert policy),
    /// and in the same round trip says where it resolves names. A call <paramref name="sent"/> from inside another's handler or
    /// check waits on a lock at most 5s, or the session's own <c>lock_timeout</c> where that's shorter: its sender holds what it
    /// locked while it waits on this one in-process, where Postgres sees no deadlock, so a lock queued behind the sender's (a
    /// migration's, on a table both read) would hold this one forever.
    /// </summary>
    private Task<Opened> ScopeAsync(string key, string platform, Enqueuer caller, bool membered, string access, CancellationToken ct, bool guest = false,
        string joining = "", string bound = "", bool sent = false, string holder = "", bool everyHolder = false, bool parentWrite = false, string consentedAt = "",
        Fence? fence = null) => db.Database.SqlQuery<Opened>(System.Runtime.CompilerServices.FormattableStringFactory.Create($$"""
        select inet_server_addr()::text as "Address", inet_server_port()::text as "Port", extract(epoch from pg_postmaster_start_time())::text as "Started",
          current_database()::text as "Database", current_user::text as "Role", current_setting('search_path') as "SearchPath", pg_backend_pid() as "Pid",
          scoped.ended as "Ended"
        from (select set_config('levee.scope', {0}, true), set_config('levee.platform', {1}, true),
          set_config('levee.subject', {2}, true), set_config('levee.system', {3}, true),
          set_config('levee.caller_scope', {4}, true), set_config('levee.caller_holder', {5}, true), set_config('levee.membered', {6}, true),
          set_config('levee.member', '', true), set_config('levee.access', {7}, true), set_config('levee.guest', {8}, true),
          set_config('levee.joining', {9}, true), set_config('levee.job_bound', {10}, true),
          set_config('levee.holder', {11}, true), set_config('levee.holders', {12}, true),
          set_config('levee.parent_write', {13}, true), set_config('levee.caller_parent', {14}, true), set_config('levee.ends', {15}, true),
          case when {16} then set_config('lock_timeout',
            (extract(epoch from least(coalesce(nullif(current_setting('lock_timeout')::interval, '0'), '5s'), '5s')) * 1000)::bigint::text, true) end, {{FencedColumn(fence)}} as ended) as scoped
        """, key, platform, caller.Subject, caller.System ? "on" : "off", caller.Scope ?? "", caller.Holder ?? "", membered ? "on" : "", access, guest ? "on" : "",
        joining, bound, holder, everyHolder ? "any" : "", parentWrite ? "on" : "", consentedAt, fence?.Mode == "exclusive" ? "on" : "", sent, fence?.Mode ?? "")).SingleAsync(ct);

    // Its arguments the batch's own: the key ({0}) and the mode ({17}).
    private string FencedColumn(Fence? fence) => fence switch
    {
        null => "false",
        { Answers: true } => $"{Schema}.levee_partition_fenced({{0}}, {{17}})",
        _ => $"{Schema}.levee_partition_fence({{0}}, {{17}}), false",
    };

    /// <summary>What the opening batch answers: where the transaction resolves names, the backend it's on, and whether its partition was ended.</summary>
    private sealed record Opened(string? Address, string? Port, string Started, string Database, string Role, string SearchPath, int Pid, bool Ended)
    {
        public IsolationTarget AsTarget() => new(Address, Port, Started, Database, Role, SearchPath);
    }

    // Installations whose runtime role holds a partition's work from its ending and is answered, not raised, where it ended, by
    // connection and schema: once it is, it is.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Fenced = new(StringComparer.Ordinal);

    /// <summary>
    /// How the opening batch holds a scoped unit to its partition, or null where the installation ends no partition (one from
    /// before 0.37.0, which can hold no ended one): a pinned read checks it in its own snapshot, any other read or write holds it
    /// shared, and the write that ends it exclusively. Answered by <c>levee_partition_fenced</c>, so an ended partition's refusal
    /// is no failed statement; where only <c>levee_partition_fence</c> is there (upgraded by a prerelease of 0.37.0), by that one,
    /// raising, and asked again next time so the upgrade is seen. Refused where the schema ends partitions and the runtime role
    /// can't hold one, and for an ending where it can't end one.
    /// </summary>
    private async Task<Fence?> FenceAsync(WorkScope scope, bool snapshot, CancellationToken ct)
    {
        if (scope.Key is null)
        {
            return null;
        }
        var mode = scope.ReadOnly ? (snapshot ? "read" : "shared") : scope.Ending is not null ? "exclusive" : "shared";
        var installation = $"{db.Database.GetConnectionString()}|{Schema}";
        if (Fenced.ContainsKey(installation))
        {
            return new(mode, Answers: true);
        }
        // The tombstone says the installation ends partitions: from then on nothing in it runs unheld.
        var reach = await db.Database.SqlQuery<FenceReach>(System.Runtime.CompilerServices.FormattableStringFactory.Create($"""
            select to_regclass('{Schema}.{LeveeSchema.PartitionEndedTable}') is not null as "Installed",
              coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_partition_fence(text, text)'), 'execute'), false) as "Granted",
              to_regprocedure('{Schema}.levee_partition_fenced(text, text)') is not null as "Answers",
              coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_partition_fenced(text, text)'), 'execute'), false) as "AnswersGranted"
            """)).SingleAsync(ct);
        if (!reach.Installed)
        {
            return scope.Ending is { } ending ? throw new InvalidOperationException(PostgresChecks.PartitionEndNotInstalled.Format(ending, Schema)) : null;
        }
        if (!reach.Granted || (reach.Answers && !reach.AnswersGranted))
        {
            throw new InvalidOperationException(PostgresChecks.PartitionFenceUngranted.Format(scope.Key, Schema));
        }
        if (reach.Answers)
        {
            Fenced.TryAdd(installation, true);
        }
        return new(mode, reach.Answers);
    }

    private sealed record FenceReach(bool Installed, bool Granted, bool Answers, bool AnswersGranted);

    /// <summary>How the opening batch holds its partition (<c>read</c>, <c>shared</c>, <c>exclusive</c>), and whether it's answered or raised.</summary>
    private sealed record Fence(string Mode, bool Answers);

    /// <summary>
    /// The tables that keep a sealed credential, once per model and target: the schema each resolves to, and the candidates a
    /// fill may prove the platform's. Only a concrete entity's column in its own one table is: one split into another table,
    /// or inherited from one, is read from a table other than the one the entity names, which proves nothing of it.
    /// </summary>
    private async Task<SealedTables> SealedTablesAsync(IsolationTarget target, CancellationToken ct)
    {
        if (isolated.SealedTables.TryGetValue((db.Model, target), out var known))
        {
            return known;
        }
        var schemas = new Dictionary<Microsoft.EntityFrameworkCore.Metadata.IEntityType, string>();
        var candidates = new Dictionary<string, SealedCandidate>(StringComparer.Ordinal);
        foreach (var type in db.Model.GetEntityTypes().Where(SealedColumns.Keeps))
        {
            var table = type.GetTableName()!;
            var relation = type.GetSchema() is { } schema ? $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}" : Identifiers.Quote(table);
            var resolved = await ResolvedAsync(relation, ct) ?? throw new RepeatedBugException(SealedChecks.SealedTableUnresolved.Format(type.ClrType.Name, relation));
            schemas[type] = resolved;
            if (type.IsAbstract() || type.GetMappingFragments(Microsoft.EntityFrameworkCore.Metadata.StoreObjectType.Table).Any())
            {
                continue;
            }
            var stored = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, type.GetSchema());
            var columns = SealedColumns.Of(type).Where(c => c.GetColumnName(stored) is not null).Select(c => (type, c)).ToList();
            if (columns.Count > 0)
            {
                candidates[relation] = candidates.TryGetValue(relation, out var held)
                    ? held with { Columns = [.. held.Columns, .. columns] }
                    : new SealedCandidate(relation, resolved, table, columns);
            }
        }
        return isolated.SealedTables.GetOrAdd((db.Model, target), new SealedTables(schemas, [.. candidates.Values]));
    }

    private Task<string?> ResolvedAsync(string relation, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        select n.nspname::text as "Value" from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
        where c.oid = pg_catalog.to_regclass({relation})
        """).SingleOrDefaultAsync(ct);

    /// <summary>
    /// The sealed columns this transaction proves the platform's: each candidate's table proven <c>ShareAcrossScopes</c> as an
    /// inbound root's is, here rather than once per Host, so a migration that moves it while old Hosts run is seen by the
    /// next transaction. The table the model's name reaches now is held for share first, so no change to its policies
    /// commits before this transaction ends, and proven only where it's still the one its slots were sealed under: a table
    /// of the same name ahead on the search path since is read in its place, and nothing it holds is proven. Proven only
    /// where a read kept across scopes is filling, the one place the mark is read; elsewhere none is, which fails closed.
    /// A <paramref name="pinned"/> read's snapshot was taken before its own lock, so the policy it reads is current only where
    /// a unit it was sent under (the fill's, or one between) on this same target held the same table as it finished beginning
    /// and holds it still, in the same transaction; elsewhere what it proves is withheld, so it's refused, saying why.
    /// </summary>
    private async Task<(IReadOnlySet<(Microsoft.EntityFrameworkCore.Metadata.IEntityType, Microsoft.EntityFrameworkCore.Metadata.IProperty)> Platform,
        IReadOnlySet<(Microsoft.EntityFrameworkCore.Metadata.IEntityType, Microsoft.EntityFrameworkCore.Metadata.IProperty)> Withheld)> PlatformAsync(
        PostgresUnitOfWork work, SealedTables tables, ITransactionWitness witness, IsolationTarget target, bool pinned, CancellationToken ct)
    {
        var platform = new HashSet<(Microsoft.EntityFrameworkCore.Metadata.IEntityType, Microsoft.EntityFrameworkCore.Metadata.IProperty)>();
        var withheld = new HashSet<(Microsoft.EntityFrameworkCore.Metadata.IEntityType, Microsoft.EntityFrameworkCore.Metadata.IProperty)>();
        if (tables.Candidates.Count == 0 || witness is not Observation { UnderSharedFill: true } observed)
        {
            return (platform, withheld);
        }
        // What a unit it was sent under held as it began was held before this one began; one on another target held another
        // table, whatever its name.
        var enclosing = new List<(string Transaction, long[] Relations)>();
        for (var sender = pinned ? observed.SentBy : null; sender is not null; sender = sender.SentBy)
        {
            if (sender.Unit is PostgresUnitOfWork { HeldAtBegin: { } held } unit && unit.Target == target)
            {
                enclosing.Add(held);
            }
        }
        foreach (var candidate in tables.Candidates)
        {
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
                command.CommandText = $"lock table {candidate.Mapped} in access share mode";
                await command.ExecuteNonQueryAsync(ct);
            }
            if (await ResolvedAsync(candidate.Mapped, ct) == candidate.Schema
                && (await TableIsolation.ProveAsync(db, $"{Identifiers.Quote(candidate.Schema)}.{Identifiers.Quote(candidate.Table)}", ct)).Isolation
                    is { Level: RootLevel.Platform })
            {
                (!pinned || await HeldByAnyAsync(enclosing, candidate.Mapped, ct) ? platform : withheld).UnionWith(candidate.Columns);
            }
        }
        // By the server's own names: a pooler's process id isn't the server's, and a process outlives its transactions.
        var begun = await db.Database.SqlQueryRaw<HeldRelations>("""
            select l.virtualtransaction as "Transaction", array_agg(l.relation::int8) as "Relations" from pg_catalog.pg_locks l
            where l.pid = pg_catalog.pg_backend_pid() and l.locktype = 'relation' and l.granted
              and l.database = (select d.oid from pg_catalog.pg_database d where d.datname = current_database())
            group by l.virtualtransaction
            """).SingleAsync(ct);
        work.HeldAtBegin = (begun.Transaction, begun.Relations);
        return (platform, withheld);
    }

    private sealed record HeldRelations(string Transaction, long[] Relations);

    /// <summary>
    /// Whether one of <paramref name="units"/> held the table <paramref name="relation"/> names here as it finished beginning and
    /// holds it still, in that same transaction: then held throughout, since a transaction lets a lock go only as it ends.
    /// </summary>
    private async Task<bool> HeldByAnyAsync(IReadOnlyList<(string Transaction, long[] Relations)> units, string relation, CancellationToken ct)
    {
        foreach (var (transaction, relations) in units)
        {
            if (await db.Database.SqlQuery<bool>($"""
                    select exists (select 1 from pg_catalog.pg_locks l
                      where l.virtualtransaction = {transaction} and l.locktype = 'relation' and l.granted
                        and l.relation = pg_catalog.to_regclass({relation}) and l.relation::int8 = any({relations})) as "Value"
                    """).SingleAsync(ct))
            {
                return true;
            }
        }
        return false;
    }

    private async Task IsolatedAsync(IsolationTarget target, CancellationToken ct)
    {
        if (!isolated.Passed.ContainsKey((db.Model, target)))
        {
            await VerifyIsolationAsync(ct);
            isolated.Passed.TryAdd((db.Model, target), 0);
        }
    }

    /// <summary>
    /// The isolation check as the Host starts, against the target the context's own connection reaches, in a read-only
    /// transaction that's rolled back: a refusal is the Host's start's, not its first operation's, and so is a database start
    /// can't reach, since what its role reaches is then unknown.
    /// </summary>
    internal async Task<IReadOnlyList<string>> ProblemsAtStartAsync(CancellationToken ct)
    {
        // Its scope's own context may be given another data source than the one the TLS and ceiling checks held.
        tls.Verify(db);
        ceilings?.Verify(db);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            LeveeTransactions.Add(tx.GetDbTransaction());
            try
            {
                await db.Database.ExecuteSqlRawAsync("set transaction read only", ct);
                var problems = new List<string>();
                try
                {
                    await IsolatedAsync((await ScopeAsync("", "off", new Enqueuer("", System: false, Scope: null), membered: false, "", ct)).AsTarget(), ct);
                }
                // A refusal of Levee's own leaves the transaction usable, so the start names every fix at once.
                catch (InvalidOperationException refused) when (Npgsql(refused) is null)
                {
                    problems.Add(refused.Message);
                }
                problems.AddRange(await ReadHeldUnwritableAsync(ct));
                // Founding and a grant's proof of its row's table read keys as the policies do from 0.15.0: before the owner's
                // upgrade, they'd judge an exact policy by the type it no longer casts to. Asked at start alone, as each
                // installation's capability is.
                if (await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                        $"select to_regprocedure('{Schema}.levee_keys_exact()') is null as \"Value\"")).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.KeysNotInstalled.Format(Schema));
                }
                // A migration recorded without UpgradeLeveeSchema() is otherwise noticed nowhere. Existence alone: the function
                // is the owner's to run, never the runtime role's.
                else if (await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                        $"select to_regprocedure('{Schema}.levee_policies_read_once()') is null as \"Value\"")).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.ReadOnceNotInstalled.Format(Schema, Schema == "public" ? "" : $"\"{Schema}\""));
                }
                // Every member's call reads a set of roles from 0.25.0: one role a member is a schema its upgrade didn't reach.
                else if (await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                        $"select {LeveeSchema.SingleRoled(Schema)} as \"Value\"")).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.RoleSetsNotInstalled.Format(Schema, Schema == "public" ? "" : $"\"{Schema}\""));
                }
                foreach (var module in modules ?? [])
                {
                    problems.AddRange(await module.AtStartAsync(db, ct));
                }
                // A Host whose catalog reads at a parent's level starts only where the schema holds a caller to its parent. Asked
                // at start alone: a first operation that needs it fails on its own, so a Host never started runs the rest.
                if (catalog?.All.Where(o => o.Level == ScopeLevel.Parent).Select(o => o.Name).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } atParent
                    && !await HoldsParentsAsync(ct))
                {
                    problems.Add(PostgresChecks.ParentLevelNotInstalled.Format(string.Join(", ", atParent), atParent.Count == 1 ? "runs" : "run", Schema));
                }
                if (catalog?.All.Where(o => o.Quota?.By == QuotaBy.Member).Select(o => o.Name).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } byMember
                    && !await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create($"""
                        select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_quota_take_value(text, text, bytea, integer, integer)'), 'execute'), false) as "Value"
                        """)).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.QuotaByMemberNotInstalled.Format(string.Join(", ", byMember), byMember.Count == 1 ? "is" : "are", Schema));
                }
                if (catalog?.All.Where(o => o.Quota?.By is QuotaBy.Parent or QuotaBy.Platform).Select(o => o.Name).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } across
                    && !await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create($"""
                        select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_quota_take_across(text, text, integer, integer)'), 'execute'), false) as "Value"
                        """)).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.QuotaAcrossNotInstalled.Format(string.Join(", ", across), across.Count == 1 ? "is" : "are", Schema));
                }
                if (catalog?.All.Where(o => o.EndsPartition).Select(o => o.Name).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } ending
                    && !await db.Database.SqlQuery<bool>($"""
                        select coalesce(bool_and(coalesce(has_function_privilege(to_regprocedure(f), 'execute'), false)), false) as "Value"
                        from unnest({LeveeSchema.EndingFunctions(Schema)}) f
                        """).SingleAsync(ct))
                {
                    problems.Add(PostgresChecks.PartitionEndNotInstalledAtStart.Format(string.Join(", ", ending), ending.Count == 1 ? "ends its partition" : "end their partitions", Schema,
                        Schema == "public" ? "" : $"\"{Schema}\""));
                }
                return problems;
            }
            finally
            {
                LeveeTransactions.Remove(tx.GetDbTransaction());
            }
        }
        // EF wraps a connection that failed in its own exception.
        catch (Exception e) when (!ct.IsCancellationRequested && Npgsql(e) is { } unreachable)
        {
            return [DatabaseTlsChecks.Handshake(e) is { } untrusted
                ? DatabaseTlsChecks.Untrusted.Format(typeof(TContext).Name,
                    DatabaseTlsChecks.Against(new NpgsqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString).RootCertificate), untrusted.Message)
                : PostgresChecks.Unreachable.Format(typeof(TContext).Name, unreachable.Message)];
        }
        static NpgsqlException? Npgsql(Exception? e) => e switch { null => null, NpgsqlException n => n, _ => Npgsql(e.InnerException) };
    }

    /// <summary>
    /// Each table the model declares one scope's (HasScopeIsolation, a module's mapping among them) held by exactly that policy
    /// on that column, wherever the context reaches it: another policy beside it, or one the app wrote of its own, would read
    /// the table's rows as its mapping didn't say; a Guid's, in anything but a uuid column, under two spellings of a key.
    /// </summary>
    private async Task<List<string>> DeclaredIsolationUnheldAsync(CancellationToken ct)
    {
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var problems = new List<string>();
        foreach (var (declared, table, column, columnType) in DeclaredIsolation.Of(db.Model))
        {
            // The table the mapping declares, as the migration isolated it: not its hierarchy's root's.
            var relation = string.Join(".", table.Split('.').Select(Quote));
            var (isolation, problem) = await TableIsolation.ProveAsync(db, relation, ct, held: true);
            // A Guid's column is a uuid, whose text is the one spelling Guid.ToString() gives its key; as text it could hold another.
            if (isolation is not { Level: RootLevel.Scope } || isolation.Column != column || (columnType == "uuid" && isolation.Type != "uuid"))
            {
                problems.Add(PostgresChecks.DeclaredIsolationMissing.Format(declared.ClrType.Name, table, column,
                    isolation is null ? problem
                    : isolation is { Level: RootLevel.Scope } && isolation.Column == column
                        ? $"its column is {isolation.Type}, not the uuid its Guid is stored as, so it could hold a key spelled another way (its case, its braces) (alter it to a uuid first, as its mapping stores it)"
                    : $"its policy isn't scope isolation on {column}"));
            }
        }
        return problems;
    }

    /// <summary>
    /// Each table the role reaches with a holder's policy, and each the model declares held (HasScopeHolderIsolation), held by
    /// exactly Levee's holder policy over exactly one scope's or partition's isolation, on the declared column; an aggregate's
    /// root among them with its holder never null, since a child's key over a null column holds it to no root's holder.
    /// </summary>
    private async Task<List<string>> HoldersUnheldAsync(string[] names, string[] theirs, CancellationToken ct)
    {
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var tables = await db.Database.SqlQuery<KeyedRelation>(System.Runtime.CompilerServices.FormattableStringFactory.Create(Reached + $$"""
            select distinct c.oid::int8 as "Oid", c.oid::regclass::text as "Name" from reached
            join pg_catalog.pg_class c on c.oid = reached.oid
            where c.relkind in ('r', 'p') and not (c.oid = any (select r from unnest({2}) t, pg_catalog.to_regclass(t) r where r is not null))
              and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = c.oid and p.polname = '{{LeveeSchema.HolderPolicy}}')
            """, names, theirs, LeveeSchema.OwnPoliced(Schema))).ToListAsync(ct);
        var problems = new List<string>();
        var proven = new Dictionary<long, RootIsolation>();
        foreach (var table in tables.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var (isolation, problem) = await TableIsolation.ProveAsync(db, "", ct, held: true, oid: table.Oid);
            if (isolation is null)
            {
                problems.Add($"{table.Name.Replace("\"", "", StringComparison.Ordinal)} ({problem})");
                continue;
            }
            proven[table.Oid] = isolation;
        }
        var language = AggregateLanguage.Of(db.Model);
        foreach (var (declared, table, column, _) in DeclaredHolders.Of(db.Model))
        {
            var relation = string.Join(".", table.Split('.').Select(Quote));
            var oid = await db.Database.SqlQuery<long>($"select coalesce(pg_catalog.to_regclass({relation})::oid::int8, 0) as \"Value\"").SingleAsync(ct);
            if (!proven.TryGetValue(oid, out var isolation))
            {
                if (!tables.Any(t => t.Oid == oid))
                {
                    problems.Add($"{table} (declared held by {column} in {declared.ClrType.Name}'s mapping, with no {LeveeSchema.HolderPolicy} policy)");
                }
                continue;
            }
            if (isolation.Holder != column)
            {
                problems.Add($"{table} (declared held by {column} in {declared.ClrType.Name}'s mapping, held by {isolation.Holder})");
            }
        }
        // What's sealed on a held row is sealed under its holder, read from the property its mapping declares it in.
        foreach (var keeping in db.Model.GetEntityTypes().Where(e => SealedColumns.Keeps(e) && SealedColumns.HolderOf(e) is null && e.GetTableName() is not null)
                     .OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var relation = AuditedAggregate.RelationOf(keeping);
            var oid = await db.Database.SqlQuery<long>($"select coalesce(pg_catalog.to_regclass({relation})::oid::int8, 0) as \"Value\"").SingleAsync(ct);
            if (proven.TryGetValue(oid, out var isolation))
            {
                problems.Add($"{relation.Replace("\"", "", StringComparison.Ordinal)} ({keeping.ClrType.Name} keeps a sealed credential, an endpoint or an OAuth grant on rows held by "
                    + $"{isolation.Holder}, and its mapping doesn't declare it: e.HasScopeHolderIsolation(c => c.<YourHolder>), so each is sealed under its row's holder)");
            }
        }
        foreach (var root in db.Model.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && language.PartsOf(e).Any()).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var relation = AuditedAggregate.RelationOf(root);
            var held = await db.Database.SqlQuery<string>($"""
                select a.attname::text as "Value" from pg_catalog.pg_policy p
                join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                  and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid and d.refobjsubid > 0
                join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = d.refobjsubid
                where p.polrelid = to_regclass({relation}) and p.polname = {LeveeSchema.HolderPolicy} and not a.attnotnull
                """).ToListAsync(ct);
            problems.AddRange(held.Distinct(StringComparer.Ordinal).Select(c =>
                $"{relation.Replace("\"", "", StringComparison.Ordinal)} ({root.ClrType.Name}'s aggregate holds parts, and its holder {c} may be null: a part's key to it can't hold it to its root's holder; make {c} not null)"));
        }
        return problems.Count == 0 ? [] : [PostgresChecks.HolderUnheld.Format(string.Join("; ", problems))];
    }

    /// <summary>
    /// Each operation of a scope's held to a root it read whose table Levee's own policies leave to platform operations to write
    /// (shared, a parent's, a partition's read-only rows, the platform's alone): its commit's lock could never be taken. A policy of the app's own that does the same is refused as
    /// such a call commits.
    /// </summary>
    private async Task<List<string>> ReadHeldUnwritableAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var operation in (catalog?.All ?? []).Where(o => !o.Platform && ReadVersioned.Is(o.InputType)).OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            if (VersionedRoots.ReadOf(db, operation.InputType).Root is not { } root)
            {
                continue;
            }
            // A parent's member writes its rows at its level where the table is theirs to write (levee_parent_member_write).
            var atParent = operation.Level == ScopeLevel.Parent && typeof(IParentScopedOperation).IsAssignableFrom(operation.InputType);
            var policy = await db.Database.SqlQuery<string>($"""
                select p.polname::text as "Value" from pg_catalog.pg_policy p
                where p.polrelid = to_regclass({AuditedAggregate.RelationOf(root)}) and p.polname in ('levee_shared_read', 'levee_parent_read', 'levee_platform_only', 'levee_partition_read')
                  and not ({atParent} and p.polname = 'levee_parent_read' and exists (select 1 from pg_catalog.pg_policy w
                    where w.polrelid = p.polrelid and w.polname = 'levee_parent_member_write'))
                """).OrderBy(p => p).FirstOrDefaultAsync(ct);
            if (policy is not null)
            {
                problems.Add(AggregateChecks.ReadHoldShared.Format(operation.InputType.Name, root.ClrType.Name, TableOf(root).Name,
                    policy switch
                    {
                        "levee_shared_read" => "shared across scopes",
                        "levee_parent_read" => "a parent's rows",
                        "levee_partition_read" => "read-only to its partition",
                        _ => "the platform's alone",
                    }));
            }
        }
        return problems;
    }

    public async Task<IUnitOfWork> BeginAsync(WorkScope scope, Principal principal, ITransactionWitness witness, CancellationToken ct, JoinRequest? join = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(witness);
        Verify();
        // A connection the Host's start didn't reach (one chosen per call) is held before it connects.
        tls.Verify(db);
        ceilings?.Verify(db);
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException($"{typeof(TContext).Name} already has a transaction: an operation's unit of work opens its own.");
        }
        // A read sees the one snapshot its first statement took, before any hold or pin: a root and its rows read in two statements
        // agree, and a move or a revoke committed since is none of what it sees. Read only, it takes no row lock, so it's never
        // refused as a serialization failure. A write holds what it checked until it commits instead. A fill kept across scopes
        // proves a sealed table's policy after locking it, which only a statement's own snapshot sees as it is once the lock is
        // held, so it reads committed, as it did before, unless it's held to a parent or a membership: that one keeps its snapshot,
        // and its proof counts only under a lock taken before it began.
        var pinned = scope.Parent is not null || (scope.Key is not null && principal is IParentScopedPrincipal or IMemberPrincipal);
        var snapshot = scope.ReadOnly && (pinned || witness is not Observation { UnderSharedFill: true });
        var tx = await db.Database.BeginTransactionAsync(snapshot ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, ct);
        witness.TransactionOpened();
        LeveeTransactions.Add(tx.GetDbTransaction());
        try
        {
            if (scope.ReadOnly)
            {
                await db.Database.ExecuteSqlRawAsync("set transaction read only", ct);
            }
            // A target the Host's start didn't reach (a connection chosen per call, a server restarted since) is checked here.
            // A member names the parent it's at; a caller held to a parent is held there by its credentials, member or not.
            var memberAtParent = scope.Parent is not null && principal is IMemberPrincipal and not IParentScopedPrincipal;
            var consentedAt = ParentBound.Of(principal);
            var fence = await FenceAsync(scope, snapshot, ct);
            var opened = await ScopeAsync(scope.Key ?? "", scope.Platform ? "on" : "off", Enqueuer.Of(principal),
                principal is IMemberPrincipal && !(scope.Parent is not null && principal is IParentScopedPrincipal),
                CredentialLimits.Stored(principal) is { } access ? System.Text.Json.JsonSerializer.Serialize(access) : "", ct, Guests.Confined(principal),
                join is null || (scope.Key is null && !memberAtParent) ? "" : join.Kind == Join.Found ? "found" : "invited",
                DeliveryBound.Of(principal) is { } bound ? System.Text.Json.JsonSerializer.Serialize(bound) : "",
                sent: witness is Observation { SentFrom.By: Sender.Kind.Handler or Sender.Kind.Check }, holder: scope.Holder ?? "", everyHolder: scope.EveryHolder,
                // A member's own write at their parent's level writes its rows; an invitee's acceptance there joins and writes none.
                parentWrite: memberAtParent && !scope.ReadOnly && join is null, consentedAt: consentedAt ?? "", fence: fence);
            if (opened.Ended)
            {
                throw new OperationRefusedException(PartitionEnded());
            }
            var target = opened.AsTarget();
            await IsolatedAsync(target, ct);
            // Before the parent's pin, which reads levee_scope(): a member's transaction has none until its membership pins it, or
            // a person's joining write joins them.
            PinnedRoles? roles = null;
            var parentPinned = false;
            var joined = Joined.None;
            if (principal is IMemberPrincipal && scope.Key is not null)
            {
                roles = await PinMemberAsync(target, scope, principal, joining: join is not null, ct);
                parentPinned = true;
                if (consentedAt is not null)
                {
                    await HeldUnderAsync(consentedAt, roles, ct);
                }
                if (join is not null && !scope.ReadOnly)
                {
                    (roles, joined) = await JoinAsync(join, roles, ct);
                }
            }
            else if (memberAtParent)
            {
                if (consentedAt is not null && consentedAt != scope.Parent)
                {
                    throw new ParentElsewhereException();
                }
                roles = await PinParentMemberAsync(target, scope.Parent!, principal, joining: join is not null, ct);
                if (join is not null && !scope.ReadOnly)
                {
                    (roles, joined) = await JoinAsync(join, roles, ct, scope.Parent);
                }
            }
            // Platform and unscoped work reads no parent's rows as its own: nothing to pin.
            if (scope.Parent is { } parent && !memberAtParent)
            {
                await HoldAsync(target, "levee_scope_parent_pin_level", parent, principal, scope, ct);
            }
            else if (scope.Key is not null && principal is IParentScopedPrincipal held)
            {
                await HoldAsync(target, "levee_scope_parent_hold", held.ParentKey, principal, scope, ct);
            }
            else if (scope.Key is not null && !parentPinned)
            {
                await PinParentAsync(target, ct);
            }
            ambient.Current = (db.Database.GetDbConnection(), tx.GetDbTransaction());
            var work = new PostgresUnitOfWork(db, tx, scope, ambient, witness, target, logs) { Pinned = roles, Joined = joined, Backend = opened.Pid,
                JoinsAtParent = memberAtParent && join is not null, AuditCommitted = auditCommitted };
            var tables = await SealedTablesAsync(target, ct);
            var (platform, withheld) = await PlatformAsync(work, tables, witness, target, snapshot && pinned, ct);
            Aggregates.Begin(db, new SealedUnit(protection, target.Database, tables.Schemas, platform, work, target)
            {
                GrantProviders = _grantProviders,
                Withheld = withheld,
            });
            return work;
        }
        catch
        {
            LeveeTransactions.Remove(tx.GetDbTransaction());
            await tx.DisposeAsync();
            throw;
        }
    }
}
