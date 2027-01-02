
namespace Levee.EntityFrameworkCore;

/// <summary>
/// Levee's schema in Postgres: the scope functions RLS policies call, and the audit table, append-only and scope-isolated.
/// Everything is qualified by the schema it lives in (<c>public</c> unless an app keeps its tables elsewhere), so policies
/// and grants hold whatever a role's <c>search_path</c> is.
/// </summary>
public static partial class LeveeSchema
{
    public const string AuditTable = "levee_audit";

    /// <summary>The aggregates each audit record's write saved, one row each: what an aggregate's history is read by.</summary>
    internal const string AuditAggregateTable = "levee_audit_aggregate";

    /// <summary>The child rows each audit record's write saved, under their root's aggregate: what was done to each, property by property.</summary>
    internal const string AuditPartTable = "levee_audit_part";

    /// <summary>How far each drain has read the audit, by the transaction that wrote each record and its id.</summary>
    internal const string EventCursorTable = "levee_event_cursor";

    /// <summary>The events each drain rejected for good, as they were built: skipped, and kept.</summary>
    internal const string EventRejectedTable = "levee_event_rejected";

    /// <summary>Every send of a billed vendor action, recorded before it left and its outcome after (<see cref="IBilledSends"/>).</summary>
    internal const string BilledSendTable = "levee_billed_send";

    /// <summary>
    /// The writes committed in each partition, a row per write until folded (<c>''</c> for a write of no tenant's: a platform
    /// operation's, an unscoped one's, the owner's across scopes): their sum is the generation a <see cref="CachedAttribute"/>
    /// read's result is kept under.
    /// </summary>
    internal const string ReadGenerationTable = "levee_read_generation";

    /// <summary>Levee's objects in <c>public</c>: <see cref="Create"/>.</summary>
    public static string Sql { get; } = Create();

    /// <summary>
    /// Run by the schema's owner, before anything uses Levee: in a migration, <see cref="LeveeMigrationBuilderExtensions.AddLeveeSchema"/>.
    /// Safe to run again: what's there is kept, never dropped or rewritten, and what's missing is made, so on an installation
    /// of this release it changes nothing, and on one from an earlier release it does what <see cref="Upgrade"/> does.
    /// </summary>
    public static string Create(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        // The leads' lock before any DDL, for Upgrade's reason; Upgrade's own taking of it again changes nothing.
        return $"""
            {TakeCredentialLeadsLock}
            {ScopeFunction(schema)}
            create or replace function {schema}.levee_append_only() returns trigger language plpgsql
              as $$ begin raise exception '% is append-only', tg_table_name; end $$;

            create table if not exists {schema}.{AuditTable} (
              id uuid primary key,
              at timestamptz not null,
              scope text,
              subject text not null,
              operation text not null,
              input jsonb not null
            );
            create index if not exists {AuditTable}_scope_at on {schema}.{AuditTable} (scope, at);
            drop trigger if exists {AuditTable}_append_only on {schema}.{AuditTable};
            {AuditAppendOnly($"{schema}.{AuditTable}", schema)}
            alter table {schema}.{AuditTable} enable row level security;
            alter table {schema}.{AuditTable} force row level security;
            {Admit($"{schema}.{AuditTable}", schema, "select")}
            {Upgrade(schema)}
            """;
    }

    /// <summary>
    /// What later releases add to an installation from before them: the audit's select and insert policies (0.0.1-alpha.2),
    /// idempotency keys (0.0.1-alpha.3), the aggregates each audit record names, its result and how it came in, and the
    /// transaction that wrote it, which product events are drained by (0.0.1-alpha.5), the record of each billed vendor
    /// send (0.0.1-alpha.5.1), the page and element a web says a write came from (0.0.1-alpha.6), the generation each
    /// partition's kept reads are under (0.0.1-alpha.6.1), the parent above each partition (0.0.1-alpha.6.3), and, in 0.0.1-alpha.6.6,
    /// a caller held to a parent, its reads at the parent's level and its claims across the parent's partitions, and each job's
    /// end with the job a billed send was made in, in 0.0.1-alpha.6.7 a vendor's deliveries, kept before they're
    /// acknowledged, in 0.0.1-alpha.6.9 a delivery bound to the platform, and in 0.8.0 who belongs to each partition and the invitations to each partition, in 0.9.0 each quota's count, a billed send's writers counted in no read's generation, and the markers of effects done once, and in 0.10.0 the origin of a billed send's tenant endpoint, who belongs to each parent and the invitations to it, a drain's rejected events asked for again, and a quota's count by a member's keyed value, and in 0.11.0 each connection's OAuth grant for a vendor and the secret a vendor's idempotency key is made under, and in 0.15.0 each of Levee's isolation policies on an app's table comparing its key exactly, and in 0.17.0 where Levee's modules are recorded, the holder inside a scope, and that holder kept with each idempotency key, once marker, audit record, billed send and job end, and in 0.17.1 the idempotency keys and once markers keyed by that holder's SHA-256 once it's long, so a holder of any length fits, and in 0.18.0 each of Levee's calls in the policies its installers wrote read once a statement, and in 0.23.0 each recorded meter's report, and in 0.32.0, where a table is searched, its search's code written again in place. API keys (0.8.0), registered clients (0.10.0) and credential leads (0.15.0) are API access's, and the platform's grants of staff (0.12.0) sign-in's (Levee.Identity), each a module of Levee's own from 0.17.0: an installation from before keeps them, and the module's install takes them over; so are a vendor's deliveries (0.0.1-alpha.6.7 to 0.12.0), the inbound module's. Part of <see cref="Create"/>, and run alone by
    /// the owner to bring an earlier installation up to date (<see cref="LeveeMigrationBuilderExtensions.UpgradeLeveeSchema"/>). Safe to run again, so a
    /// migration history that has both makes them once.
    /// </summary>
    public static string Upgrade(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        // Membership first, since it defines levee_scope() as every later part reads it; parents and holders before what reads a
        // transaction's parent or holder (idempotency keys, generations, the audit); the once markers before what a job's end reads of them. The leads'
        // lock before all of it, as every owner's step takes it first (then the modules' lock, then DDL): a migration that goes on
        // to write the leads, or install a module, never holds this DDL's locks while it waits for another schema's owner.
        return TakeCredentialLeadsLock + "\n" + Membership(schema) + "\n" + Parents(schema) + "\n" + Holders(schema) + "\n" + Idempotency(schema) + "\n" + Audit(schema) + "\n" + ReadGenerations(schema) + "\n" + BilledSends(schema) + "\n" + Usage(schema) + "\n" + Once(schema) + "\n" + OAuthGrants(schema) + "\n" + JobEnds(schema) + "\n" + Founding(schema) + "\n" + ParentMembership(schema) + "\n" + TenantRoles(schema) + "\n" + Quotas(schema) + "\n" + VendorKeys(schema) + "\n" + KeptAnswers(schema) + "\n" + AggregateFunctions(schema) + "\n" + ExactKeys(schema) + "\n" + ReadOncePolicies(schema) + "\n" + ModuleRegistry(schema) + "\n" + Ending(schema) + "\n" + Retention(schema) + "\n" + AccountEnding(schema) + "\n" + SearchUpgrade(schema);
    }

    /// <summary>
    /// The generation each partition's kept reads are under (0.0.1-alpha.6.1): how many writes have committed there, as the
    /// reading transaction sees them. Postgres makes commits visible in one order, so two snapshots that count as many of a
    /// partition's writes see the same ones, and a count names what a read saw. Each write adds a row of its own (a trigger
    /// on the audit, in the write's transaction), so no write waits on another's; now and then one folds the rows no other
    /// transaction holds into one, skipping, never waiting on, any it can't take, so a read sums a few. The runtime role
    /// reads only its own transaction's, through <c>levee_read_generations</c>, and reaches the table not at all.
    /// </summary>
    private static string ReadGenerations(string schema) => $$"""
            create table if not exists {{schema}}.{{ReadGenerationTable}} (
              partition text not null,
              writes bigint not null
            );
            create index if not exists {{ReadGenerationTable}}_partition on {{schema}}.{{ReadGenerationTable}} (partition);
            -- A write in p_scope's partition, counted in this transaction: what's before the scope's first ':' (a tenant, whose
            -- modes share it), as LeveeSchema.PartitionIsolation reads it; '' for a write in no tenant's scope, which every
            -- read's key holds too. Every sixteenth transaction folds the rows no other holds, by its id, so how often is
            -- the same on every run.
            create or replace function {{schema}}.levee_read_generation_count(p_scope text) returns void language plpgsql
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := coalesce(split_part(p_scope, '{{WorkScope.PartitionSeparator}}', 1), '');
              begin
                insert into {{schema}}.{{ReadGenerationTable}} (partition, writes) values (v_partition, 1);
                if pg_current_xact_id()::text::bigint % 16 = 0 then
                  with folded as (
                    delete from {{schema}}.{{ReadGenerationTable}} g where g.ctid = any (array(
                      select f.ctid from {{schema}}.{{ReadGenerationTable}} f where f.partition = v_partition for update skip locked))
                    returning g.writes)
                  insert into {{schema}}.{{ReadGenerationTable}} (partition, writes) select v_partition, sum(writes) from folded having count(*) > 0;
                end if;
              end $$;
            create or replace function {{schema}}.levee_read_generation_bump() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$ begin perform {{schema}}.levee_read_generation_count(new.scope); return null; end $$;
            drop trigger if exists {{AuditTable}}_read_generation on {{schema}}.{{AuditTable}};
            create trigger {{AuditTable}}_read_generation after insert on {{schema}}.{{AuditTable}}
              for each row execute function {{schema}}.levee_read_generation_bump();
            -- The transaction's own partition's generation and the shared one, as '<partition>:<shared>', and the parent it reads
            -- its parent's rows as, after a '|': a partition moved to another parent reads other rows under the same counts.
            -- Null for a platform operation's, which nothing keeps.
            create or replace function {{schema}}.levee_read_generations() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
                select case when {{schema}}.levee_platform() then null else
                  coalesce((select sum(g.writes) from {{schema}}.{{ReadGenerationTable}} g
                    where {{schema}}.levee_scope() <> '' and g.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)), 0)::text
                  || ':' || coalesce((select sum(g.writes) from {{schema}}.{{ReadGenerationTable}} g where g.partition = ''), 0)::text
                  || '|' || coalesce({{schema}}.levee_parent(), '') end
              $$;
            revoke all on table {{schema}}.{{ReadGenerationTable}} from public;
            revoke all on function {{schema}}.levee_read_generation_bump() from public;
            revoke all on function {{schema}}.levee_read_generation_count(text) from public;
            revoke all on function {{schema}}.levee_read_generations() from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{schema}}.levee_read_generations() to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// The record of each billed vendor send. The runtime role reads it, held to its scope as the audit is, and adds to it only
    /// through <c>levee_billed_send_begin</c> (stamped with the transaction's time, before anything is sent) and
    /// <c>levee_billed_send_end</c> (its outcome, once, after): it can neither backdate a send, change an outcome once
    /// recorded, nor remove one.
    /// </summary>
    private static string BilledSends(string schema) => $"""
            create table if not exists {schema}.{BilledSendTable} (
              id uuid primary key,
              at timestamptz not null,
              scope text,
              subject text not null,
              operation text not null,
              provider text not null,
              action text not null,
              outcome text check (outcome in ('answered', 'failed', 'unsent')),
              status integer,
              failure text,
              may_have_reached boolean,
              attempts integer,
              ended_at timestamptz
            );
            -- By its definition alone, so no send from before is rewritten: each keeps a null connection.
            alter table {schema}.{BilledSendTable} add column if not exists connection text;
            -- The send it's sent again after, its credential refused: null for every send from before, and any other.
            alter table {schema}.{BilledSendTable} add column if not exists retry_of uuid;
            -- The origin of the tenant's endpoint it went to, never its path: null for every send from before, and any to a provider's own address.
            alter table {schema}.{BilledSendTable} add column if not exists origin text;
            {HeldRecord(schema, BilledSendTable)}
            create index if not exists {BilledSendTable}_scope_at on {schema}.{BilledSendTable} (scope, at);
            create index if not exists {BilledSendTable}_at on {schema}.{BilledSendTable} (at, id);
            alter table {schema}.{BilledSendTable} enable row level security;
            alter table {schema}.{BilledSendTable} force row level security;
            -- The scope a send is recorded in: the transaction's own, null for a platform operation's.
            create or replace function {schema}.levee_billed_send_scope() returns text language sql stable
              as $$ select case when {schema}.levee_platform() then null else {schema}.levee_scope() end $$;
            -- A tenant's sends are its scope's; an unscoped operation's are kept under '' (its scope), apart from a platform
            -- operation's, kept under null, which only the platform reads or writes. A read at a parent's level has no scope
            -- either, and isn't an unscoped operation: it reads none.
            drop policy if exists levee_scope on {schema}.{BilledSendTable};
            drop policy if exists levee_billed_send_read on {schema}.{BilledSendTable};
            create policy levee_billed_send_read on {schema}.{BilledSendTable} for select
              using ({Platform(schema)} or (scope = (select {schema}.levee_scope()) and not (select {schema}.levee_parent_level())));
            drop policy if exists levee_billed_send_insert on {schema}.{BilledSendTable};
            create policy levee_billed_send_insert on {schema}.{BilledSendTable} for insert
              with check (scope is not distinct from (select {schema}.levee_billed_send_scope()));
            drop policy if exists levee_billed_send_update on {schema}.{BilledSendTable};
            create policy levee_billed_send_update on {schema}.{BilledSendTable} for update
              using (scope is not distinct from (select {schema}.levee_billed_send_scope()))
              with check (scope is not distinct from (select {schema}.levee_billed_send_scope()));
            {Admit($"{schema}.{BilledSendTable}", schema, "select")}
            -- Each writer holds itself to the transaction's scope, whoever owns it: an owner above row-level security (a
            -- superuser, one that bypasses it) would otherwise write and close any scope's send.
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text);
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text);
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid);
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text);
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text, p_retry_of uuid, p_origin text)
              returns uuid language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_scope text := {schema}.levee_billed_send_scope();
              declare v_id uuid;
              begin
                if p_scope is distinct from v_scope then
                  raise exception 'A billed send is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
                end if;
                -- The id of the row the insert made, none when something skipped it (a trigger of anyone's): the send isn't made then.
                insert into {schema}.{BilledSendTable} (id, at, scope, subject, operation, provider, action, connection, retry_of, origin)
                  values (p_id, now(), v_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin)
                  returning id into v_id;
                -- Counted in no read's generation: a read of the record (IBilledSends) keeps nothing, and a kept read that
                -- made the send isn't dropped by its own record.
                return v_id;
              end $$;
            -- Once: an outcome recorded is never changed, and a send of another scope's is never reached. Answers whether it closed one.
            drop function if exists {schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer);
            create function {schema}.levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean,
              p_attempts integer)
              returns boolean language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              begin
                update {schema}.{BilledSendTable}
                  set outcome = p_outcome, status = p_status, failure = p_failure, may_have_reached = p_may_have_reached, attempts = p_attempts,
                    ended_at = clock_timestamp()
                  where id = p_id and outcome is null and scope is not distinct from {schema}.levee_billed_send_scope()
                    and coalesce(holder, '') = {schema}.levee_holder() and every_holder = {schema}.levee_holders_any();
                return found;
              end $$;
            -- alpha.6's, alpha.6.1's and 0.9.0's writers, kept as ones that name no connection, no send retried or no endpoint's
            -- origin: an instance of any still running as the owner upgrades (a rolling deploy) records its sends, and one that
            -- restarts finds the writer its start check asks for.
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text, p_retry_of uuid)
              returns uuid language sql
              as $$ select {schema}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null) $$;
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text)
              returns uuid language sql
              as $$ select {schema}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, null, null) $$;
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text)
              returns uuid language sql
              as $$ select {schema}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, null, null, null) $$;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text) from public;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid) from public;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text) from public;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text) from public;
            revoke all on function {schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text), '
                  || '{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
                  || '{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_begin(uuid, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Row-level security on <paramref name="table"/>: an operation sees and writes only rows whose <paramref name="column"/> is
    /// its scope, spelled exactly as the column's own text (<see cref="Keyed"/>); a platform operation, every row. Forced, so
    /// even the table's owner is held to it. <paramref name="schema"/> is where Levee's functions are. Run on a table under
    /// another of Levee's isolations it takes their place, and kept reads move on. A parent's rows, read by its partitions:
    /// <see cref="ParentIsolation"/>.
    /// </summary>
    public static string Isolation(string table, string column, string schema = "public") => Isolated(table, column, schema, partition: false);

    /// <summary>
    /// Row-level security on <paramref name="table"/> by the scope's partition: an operation sees and writes only rows whose
    /// <paramref name="column"/> is the partition of its scope's key (what's before its first <c>:</c>, the whole key when it
    /// has none), so every subscope of one partition (a tenant's live and test modes) shares the rows; a platform operation,
    /// every row. Forced, as <see cref="Isolation"/> is, and checked as the app starts as any policy is.
    /// </summary>
    public static string PartitionIsolation(string table, string column, string schema = "public") => Isolated(table, column, schema, partition: true);

    /// <summary>
    /// Each table <paramref name="model"/> declares one scope's (<see cref="LeveeIsolationExtensions.HasScopeIsolation"/>) given
    /// <see cref="Isolation"/> on its declared column, in place of any isolation of Levee's it had (a policy of the app's own
    /// refuses it), so running it again changes nothing, a later model's column takes over, and cached reads move on.
    /// </summary>
    internal static string DeclaredIsolation(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyModel model, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var sql = new System.Text.StringBuilder();
        foreach (var (_, table, column, _) in EntityFrameworkCore.DeclaredIsolation.Of(model))
        {
            var literal = Relation(table, nameof(table)).Replace("'", "''", StringComparison.Ordinal);
            sql.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $$"""
                do $levee$
                declare v_table regclass := '{{literal}}'::regclass;
                declare v_other text;
                begin
                  -- Levee's own isolations give way, so a table shared before is one scope's after; one of the app's own refuses it.
                {{DropLevees("v_table")}}
                  select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table and p.polname <> '{{HolderPolicy}}';
                  if v_other is not null then
                    raise exception '% has policies of its own (%), which would read beside the scope''s', v_table, v_other
                      using hint = 'Drop them first: a table its mapping declares one scope''s has Levee''s policy alone.';
                  end if;
                end $levee$;
                """).AppendLine(Isolation(table, column, schema));
        }
        foreach (var (_, table, column, _) in DeclaredHolders.Of(model))
        {
            sql.AppendLine(HolderIsolation(table, column, schema));
        }
        return sql.ToString();
    }

    /// <summary>The types a scope, partition or parent key is held in: those whose own text is one spelling of each value.</summary>
    internal static string[] KeyTypes => ["text", "character varying", "uuid", "smallint", "integer", "bigint"];

    /// <summary><see cref="KeyTypes"/> as SQL's list of their types, compared by oid: a name as printed depends on the session's quoting.</summary>
    internal const string KeyTypeList =
        "'pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype";

    /// <summary>
    /// <paramref name="column"/> owns the rows <paramref name="key"/> names: the column's own text compared with the key, byte
    /// for byte. Cast to the column's type, or compared under its collation, two spellings of one key ('01' and '1', a
    /// uuid's case or braces, text a case-insensitive collation takes as one) would reach the same rows. Postgres prints it
    /// as <see cref="TableIsolation"/> reads it back.
    /// </summary>
    internal static string Keyed(string column, string key) =>
        $"({column})::text operator(pg_catalog.=) (select nullif({key}, '')) collate pg_catalog.\"C\"";

    /// <summary>
    /// The platform's admission as every policy of Levee's reads it: in a scalar subquery, evaluated once a statement rather
    /// than again for each row the policy filters.
    /// </summary>
    internal static string Platform(string schema) => $"(select {schema}.levee_platform())";

    /// <summary>The scope's partition, as every partition's policy reads it.</summary>
    private static string PartitionOf(string schema) => $"split_part({schema}.levee_scope(), '{WorkScope.PartitionSeparator}', 1)";

    private static string Isolated(string table, string column, string schema, bool partition)
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var quoted = Quoted(column, nameof(column));
        var owns = Keyed(quoted, partition ? PartitionOf(schema) : $"{schema}.levee_scope()");
        return $"""
            {KeyColumnHeld(relation, column)}
            alter table {relation} enable row level security;
            alter table {relation} force row level security;
            create policy levee_scope on {relation}
              using ({Platform(schema)} or {owns})
              with check ({Platform(schema)} or {owns});
            {Admit(relation, schema, "select, insert, update, delete")}
            {ReadsMoveOn(schema)}
            """;
    }

    /// <summary>
    /// Refuses a key column of a type outside <see cref="KeyTypes"/>, then, where <paramref name="drop"/>, drops Levee's own
    /// policies on the table, so the installer's policy takes their place in the same statement.
    /// </summary>
    private static string KeyColumnHeld(string relation, string column, bool drop = true)
    {
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            declare v_table regclass := '{literal}'::regclass;
            declare v_type regtype;
            declare v_number boolean;
            begin
              select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
                where a.attrelid = v_table and a.attname = '{column}' and a.attnum > 0 and not a.attisdropped;
              if v_type is null then
                raise exception '% has no column {column}', v_table;
              end if;
              if v_type not in ({KeyTypeList}) then
                raise exception '%.{column} is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
                  using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
                    || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
                    || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
                    || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, '{column}',
                    case when v_number then 'bigint' else 'text' end,
                    case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
              end if;
            {(drop ? DropLevees("v_table") : "")}
            end $levee$;
            """;
    }

    /// <summary>
    /// Holds a child row's scope to its root's: a key from <paramref name="table"/>'s (<paramref name="key"/>,
    /// <paramref name="column"/>) to <paramref name="root"/>'s (<paramref name="rootKey"/>, <paramref name="column"/>), deleted
    /// with it, so a child under a root is always the root's scope and loads whenever it does. Beside the child table's own
    /// <see cref="Isolation"/> on <paramref name="column"/>, the same policy as its root's; both are checked as the app starts.
    /// The root gets the unique key it needs once, however many child tables it holds. The key compares the two scopes as
    /// their column's type does, so both are a key's type (<see cref="KeyTypes"/>) under a deterministic collation: a
    /// case-insensitive one would hold a child spelled <c>ACME</c> under a root of <c>acme</c>, which the policies keep apart.
    /// </summary>
    public static string ChildOf(string table, string key, string root, string rootKey, string column)
    {
        var (child, parent) = (Relation(table, nameof(table)), Relation(root, nameof(root)));
        var (own, of, scope) = (Quoted(key, nameof(key)), Quoted(rootKey, nameof(rootKey)), Quoted(column, nameof(column)));
        var unique = $"{root[(root.LastIndexOf('.') + 1)..]}_levee_scope_key";
        var held = $"{table[(table.LastIndexOf('.') + 1)..]}_levee_root";
        Quoted(unique, nameof(root));
        Quoted(held, nameof(table));
        return $"""
            do $levee$
            declare v_loose text;
            begin
              select string_agg(a.attrelid::regclass::text || '.' || a.attname || ' (' || pg_catalog.format_type(a.atttypid, a.atttypmod)
                  || coalesce(' collate ' || c.collname, '') || ')', ', ') into v_loose
                from pg_catalog.pg_attribute a left join pg_catalog.pg_collation c on c.oid = a.attcollation
                where a.attrelid in ('{child.Replace("'", "''", StringComparison.Ordinal)}'::regclass, '{parent.Replace("'", "''", StringComparison.Ordinal)}'::regclass)
                  and a.attname = '{column}'
                  and (a.atttypid not in ({KeyTypeList}) or not coalesce(c.collisdeterministic, true));
              if v_loose is not null then
                raise exception 'A child''s key to its root would take two spellings of a scope as one: %', v_loose
                  using hint = 'Fix: the scope column of a child and its root is text or varchar under a deterministic collation (alter column ... type text collate "default"), or a uuid or integer.';
              end if;
              if not exists (select 1 from pg_catalog.pg_constraint where conrelid = '{parent}'::regclass and conname = '{unique}') then
                alter table {parent} add constraint "{unique}" unique ({of}, {scope});
              end if;
            end $levee$;
            alter table {child} add constraint "{held}" foreign key ({own}, {scope}) references {parent} ({of}, {scope}) on delete cascade;
            """;
    }

    /// <summary>
    /// Holds <paramref name="table"/>'s feed (<see cref="LeveeFeedExtensions.HasFeed"/>): every insert's <c>levee_txid</c> is
    /// its own transaction's, whatever the insert said, and an update of it or of <paramref name="key"/> is refused, so no
    /// row is ever placed behind a cursor already handed out. Run by the owner after the column is added; safe to run again.
    /// <paramref name="schema"/> is where Levee's functions are.
    /// </summary>
    public static string Feed(string table, string key, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var column = Quoted(key, nameof(key));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            declare v_table regclass := '{literal}'::regclass;
            begin
              if not exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname = '{Feeds.Column}'
                             and a.atttypid = 'xid8'::regtype and a.attnotnull and not a.attisdropped) then
                raise exception '% has no {Feeds.Column} xid8 not null', v_table
                  using hint = 'Fix: e.HasFeed() in the model, and this after the migration EF writes for it, which adds the column.';
              end if;
              if (select array_agg(a.attname::text) from pg_catalog.pg_index i
                  join pg_catalog.pg_attribute a on a.attrelid = i.indrelid and a.attnum = any (i.indkey)
                  where i.indrelid = v_table and i.indisprimary) is distinct from array['{key}'] then
                raise exception '%''s primary key isn''t {key} alone, so a cursor can''t name the row it''s past', v_table;
              end if;
            end $levee$;
            create or replace function {schema}.levee_feed_insert() returns trigger language plpgsql
              as $$ begin NEW.{Feeds.Column} := pg_catalog.pg_current_xact_id(); return NEW; end $$;
            create or replace function {schema}.levee_feed_kept() returns trigger language plpgsql
              as $$ begin raise exception '%''s {Feeds.Column} and key are kept as inserted: a row moved in the feed could sit behind a cursor', tg_table_name; end $$;
            drop trigger if exists levee_feed_insert on {relation};
            create trigger levee_feed_insert before insert on {relation} for each row execute function {schema}.levee_feed_insert();
            drop trigger if exists levee_feed_kept on {relation};
            create trigger levee_feed_kept before update of {Feeds.Column}, {column} on {relation} for each row
              when (OLD.{Feeds.Column} is distinct from NEW.{Feeds.Column} or OLD.{column} is distinct from NEW.{column})
              execute function {schema}.levee_feed_kept();
            """;
    }

    /// <summary>
    /// Row-level security on a table every scope reads (plans, countries, feature flags), which only a platform operation
    /// writes. Every table the app's context maps has a policy, this one or <see cref="Isolation"/>: one with none is refused
    /// before the first operation, so a forgotten policy fails closed instead of opening the table to every tenant.
    /// </summary>
    public static string Shared(string table, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        table = Relation(table, nameof(table));
        var literal = table.Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            begin
              if exists (select 1 from pg_catalog.pg_policy p where p.polrelid = '{literal}'::regclass and p.polname = '{HolderPolicy}') then
                raise exception '% is held by holder ({HolderPolicy}), and a holder is inside a scope: shared, its unheld rows would be every scope''s', '{literal}'::regclass
                  using hint = 'Fix: keep it under its scope''s isolation, or drop policy {HolderPolicy} on it first.';
              end if;
            end $levee$;
            alter table {table} enable row level security;
            alter table {table} force row level security;
            create policy levee_shared_read on {table} for select using (true);
            create policy levee_shared_write on {table} for all
              using ({Platform(schema)}) with check ({Platform(schema)});
            {Admit(table, schema, "select, insert, update, delete")}
            """;
    }

    /// <summary>
    /// Row-level security on a table no tenant reaches (secrets, staff, a challenge sent before anyone exists): only a platform
    /// operation reads or writes it, and every other operation sees no row and writes none. Forced, granted and checked at
    /// start as <see cref="Isolation"/> and <see cref="Shared"/> are, where a policy of the app's own is neither granted nor vouched for.
    /// </summary>
    public static string PlatformOnly(string table, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        table = Relation(table, nameof(table));
        var literal = table.Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            declare v_table regclass := '{literal}'::regclass;
            declare v_other text;
            begin
              -- Levee's own isolations give way, so no permissive policy of theirs is left beside it to read the table open.
            {DropLevees("v_table")}
              select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
              if v_other is not null then
                raise exception '% has policies of its own (%), which would read beside the platform''s', v_table, v_other
                  using hint = 'Drop them first: a table only the platform reaches has Levee''s policy alone.';
              end if;
            end $levee$;
            alter table {table} enable row level security;
            alter table {table} force row level security;
            create policy levee_platform_only on {table}
              using ({Platform(schema)}) with check ({Platform(schema)});
            {Admit(table, schema, "select, insert, update, delete")}
            {ReadsMoveOn(schema)}
            """;
    }

    /// <summary>
    /// Row-level security on <paramref name="table"/> by the scope's partition, read-only to it: an operation reads only the
    /// rows whose <paramref name="column"/> is its scope's partition, in every subscope, as <see cref="PartitionIsolation"/>
    /// reads them, and writes none; only a platform operation writes, as a <see cref="Shared"/> table is written. Run on a
    /// table under another of Levee's isolations it takes their place in the same statement; any policy that isn't Levee's is
    /// refused, since Postgres admits a row any one policy admits. Forced, and checked as the app starts as any policy is.
    /// </summary>
    public static string PartitionReadOnly(string table, string column, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var quoted = Quoted(column, nameof(column));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        return $"""
            do $levee$
            begin
              -- A schema from before 0.12.0 founds a partition without looking at these rows, so one the platform seeded reads as
              -- untaken; levee_quota_take_across is what the same upgrade adds.
              if to_regprocedure('{schema}.levee_partition_written(text)') is not null
                and to_regprocedure('{schema}.levee_quota_take_across(text, text, integer, integer)') is null then
                raise exception 'Levee''s schema predates a partition''s read-only rows'
                  using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
              end if;
            end $levee$;
            {KeyColumnHeld(relation, column)}
            do $levee$
            declare v_table regclass := '{literal}'::regclass;
            declare v_other text;
            begin
              select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
              if v_other is not null then
                raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
                  using hint = 'Fix: drop them: a partition''s read-only rows are only as held as the loosest policy on them.';
              end if;
            end $levee$;
            alter table {relation} enable row level security;
            alter table {relation} force row level security;
            create policy levee_partition_read on {relation} for select
              using ({Platform(schema)} or {Keyed(quoted, PartitionOf(schema))});
            create policy levee_partition_write on {relation} for all
              using ({Platform(schema)}) with check ({Platform(schema)});
            {Admit(relation, schema, "select, insert, update, delete")}
            {ReadsMoveOn(schema)}
            """;
    }

    /// <summary>Every kept read moves on (a write of no tenant's): what a table's new policy shows a scope isn't what it was kept under.</summary>
    private static string ReadsMoveOn(string schema) => $"""
        do $levee$
        begin
          if to_regprocedure('{schema}.levee_read_generation_count(text)') is not null then
            perform {schema}.levee_read_generation_count('');
          end if;
        end $levee$;
        """;

    /// <summary>Every policy one of Levee's installers writes on an app's table.</summary>
    internal static string[] LeveePolicies =>
        ["levee_scope", "levee_shared_read", "levee_shared_write", "levee_parent_read", "levee_parent_write", "levee_parent_member_write", "levee_platform_only", "levee_partition_read", "levee_partition_write"];

    /// <summary><see cref="LeveePolicies"/> as SQL's list of literals.</summary>
    private static string LeveePolicyList => string.Join(", ", LeveePolicies.Select(p => $"'{p}'"));

    /// <summary>Drops each of Levee's own policies on the table <paramref name="table"/> (a plpgsql regclass) names, inside a <c>do</c> block.</summary>
    private static string DropLevees(string table) => string.Join("\n", LeveePolicies.Select(p => $"  execute format('drop policy if exists {p} on %s', {table});"));

    /// <summary>
    /// Refuses every update and delete on <paramref name="table"/>, whoever asks, but, where the table's kept for a period after
    /// a partition ends (<see cref="KeepAfterEnding"/>), Levee's removal of its rows past that period, whichever is declared first.
    /// </summary>
    public static string AppendOnly(string table, string schema = "public")
    {
        var trigger = AuditAppendOnly(table, schema);
        var relation = Relation(table, nameof(table));
        return $"""
            {trigger}
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_partition_kept_hold(regclass)') is not null then
                perform {schema}.levee_partition_kept_hold('{relation}'::regclass);
              end if;
            end $levee$;
            """;
    }

    /// <summary>The audit's own: every update and delete on <paramref name="table"/> refused, whoever asks.</summary>
    private static string AuditAppendOnly(string table, string schema)
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var trigger = Quoted(table[(table.LastIndexOf('.') + 1)..] + "_append_only", nameof(table));
        return $"create trigger {trigger} before update or delete on {relation} for each row execute function {schema}.levee_append_only();";
    }

    internal static void Identifier(string name, string parameter)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException(PostgresChecks.NotAnIdentifier.Format(name, parameter), parameter);
        }
    }

    /// <summary>A table, or schema.table, each part quoted as EF quotes it: <c>Invoices</c> is <c>"Invoices"</c>, not <c>invoices</c>.</summary>
    private static string Relation(string table, string parameter) => table.Split('.') switch
    {
        [var name] => Quoted(name, parameter),
        [var own, var name] => $"{Quoted(own, parameter)}.{Quoted(name, parameter)}",
        _ => throw Unquotable(table, parameter),
    };

    // Letters, digits and underscores only, so the quoted name is safe bare, in a string literal and in a dollar quote alike.
    private static string Quoted(string name, string parameter) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{Nd}_]*\z") ? $"\"{name}\"" : throw Unquotable(name, parameter);

    private static ArgumentException Unquotable(string name, string parameter) => new(PostgresChecks.Unquotable.Format(name, parameter), parameter);
}
