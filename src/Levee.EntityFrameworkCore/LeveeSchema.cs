using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Levee.EntityFrameworkCore;

/// <summary>One audited operation: who, what, where, with its input as the audit keeps it (secrets redacted). Append-only.</summary>
public sealed class LeveeAuditRecord
{
    public required Guid Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public string? Scope { get; init; }
    public required string Subject { get; init; }
    public required string Operation { get; init; }
    public required string Input { get; init; }

    /// <summary>What the write answered, redacted as its input is; null in a record from before 0.0.1-alpha.5.</summary>
    public string? Result { get; init; }

    /// <summary><c>user</c>, <c>anonymous</c>, <c>system</c> or <c>operator</c>, as the principal declared (<see cref="Principal.Kind"/>).</summary>
    public string? SubjectKind { get; init; }

    /// <summary>The entry point that sent it: <c>http</c>, <c>mcp</c>, <c>job</c>, <c>process</c>, <c>operation</c>, <c>app</c>.</summary>
    public string? Entry { get; init; }

    /// <summary>How the principal was established (<see cref="Principal.Credential"/>).</summary>
    public string? Credential { get; init; }

    public string? TraceId { get; init; }

    public string? AppVersion { get; init; }

    /// <summary>The product events its handler tracked, which commit with it.</summary>
    public string? Events { get; init; }
}

/// <summary>
/// Levee's schema in Postgres: the scope functions RLS policies call, and the audit table, append-only and scope-isolated.
/// Everything is qualified by the schema it lives in (<c>public</c> unless an app keeps its tables elsewhere), so policies
/// and grants hold whatever a role's <c>search_path</c> is.
/// </summary>
public static class LeveeSchema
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
        return $"""
            create or replace function {schema}.levee_scope() returns text language sql stable
              as $$ select coalesce(current_setting('levee.scope', true), '') $$;
            create or replace function {schema}.levee_platform() returns boolean language sql stable
              as $$ select coalesce(current_setting('levee.platform', true), '') = 'on' $$;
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
            {AppendOnly($"{schema}.{AuditTable}", schema)}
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
    /// send (0.0.1-alpha.5.1), the page and element a web says a write came from (0.0.1-alpha.6), and the generation each
    /// partition's kept reads are under (0.0.1-alpha.6.1). Part of <see cref="Create"/>, and run alone by the owner to bring an earlier
    /// installation up to date (<see cref="LeveeMigrationBuilderExtensions.UpgradeLeveeSchema"/>). Safe to run again, so a
    /// migration history that has both makes them once.
    /// </summary>
    public static string Upgrade(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        // Generations before the billed sends' writers, which count in them.
        return Idempotency(schema) + "\n" + Audit(schema) + "\n" + ReadGenerations(schema) + "\n" + BilledSends(schema);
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
            -- The transaction's own partition's generation and the shared one, as '<partition>:<shared>'; null for a platform
            -- operation's, which nothing keeps.
            create or replace function {{schema}}.levee_read_generations() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
                select case when {{schema}}.levee_platform() then null else
                  coalesce((select sum(g.writes) from {{schema}}.{{ReadGenerationTable}} g
                    where {{schema}}.levee_scope() <> '' and g.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)), 0)::text
                  || ':' || coalesce((select sum(g.writes) from {{schema}}.{{ReadGenerationTable}} g where g.partition = ''), 0)::text end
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
            create index if not exists {BilledSendTable}_scope_at on {schema}.{BilledSendTable} (scope, at);
            create index if not exists {BilledSendTable}_at on {schema}.{BilledSendTable} (at, id);
            alter table {schema}.{BilledSendTable} enable row level security;
            alter table {schema}.{BilledSendTable} force row level security;
            -- The scope a send is recorded in: the transaction's own, null for a platform operation's.
            create or replace function {schema}.levee_billed_send_scope() returns text language sql stable
              as $$ select case when {schema}.levee_platform() then null else {schema}.levee_scope() end $$;
            -- A tenant's sends are its scope's; an unscoped operation's are kept under '' (its scope), apart from a platform
            -- operation's, kept under null, which only the platform reads or writes.
            drop policy if exists levee_scope on {schema}.{BilledSendTable};
            drop policy if exists levee_billed_send_read on {schema}.{BilledSendTable};
            create policy levee_billed_send_read on {schema}.{BilledSendTable} for select
              using ({schema}.levee_platform() or scope = {schema}.levee_scope());
            drop policy if exists levee_billed_send_insert on {schema}.{BilledSendTable};
            create policy levee_billed_send_insert on {schema}.{BilledSendTable} for insert
              with check (scope is not distinct from {schema}.levee_billed_send_scope());
            drop policy if exists levee_billed_send_update on {schema}.{BilledSendTable};
            create policy levee_billed_send_update on {schema}.{BilledSendTable} for update
              using (scope is not distinct from {schema}.levee_billed_send_scope())
              with check (scope is not distinct from {schema}.levee_billed_send_scope());
            {Admit($"{schema}.{BilledSendTable}", schema, "select")}
            -- Each writer holds itself to the transaction's scope, whoever owns it: an owner above row-level security (a
            -- superuser, one that bypasses it) would otherwise write and close any scope's send.
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text);
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text);
            drop function if exists {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid);
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text, p_retry_of uuid)
              returns uuid language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_scope text := {schema}.levee_billed_send_scope();
              declare v_id uuid;
              begin
                if p_scope is distinct from v_scope then
                  raise exception 'A billed send is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
                end if;
                -- The id of the row the insert made, none when something skipped it (a trigger of anyone's): the send isn't made then.
                insert into {schema}.{BilledSendTable} (id, at, scope, subject, operation, provider, action, connection, retry_of)
                  values (p_id, now(), v_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of)
                  returning id into v_id;
                -- A record a handler reads (IBilledSends), committed apart from any audit: a kept read of it is dropped as it commits.
                perform {schema}.levee_read_generation_count(v_scope);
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
                  where id = p_id and outcome is null and scope is not distinct from {schema}.levee_billed_send_scope();
                if found then
                  perform {schema}.levee_read_generation_count({schema}.levee_billed_send_scope());
                end if;
                return found;
              end $$;
            -- alpha.6's and alpha.6.1's writers, kept as ones that name no connection or no send retried: an instance of either
            -- still running as the owner upgrades (a rolling deploy) records its sends, and one that restarts finds the writer
            -- its start check asks for.
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text)
              returns uuid language sql
              as $$ select {schema}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, null) $$;
            create function {schema}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text)
              returns uuid language sql
              as $$ select {schema}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, null, null) $$;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid) from public;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text) from public;
            revoke all on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text) from public;
            revoke all on function {schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
                  || '{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_begin(uuid, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// The audit's policies and how the runtime role adds to it: only through <c>levee_audit_write</c>, as the owner, stamped
    /// with the transaction's own time. It holds no insert, update or delete of its own, so it can neither backdate a record
    /// nor change or remove one. Each record names the aggregates its write saved, a row each, keyed for a lookup by one
    /// aggregate: text equality is leakproof, so row-level security lets the runtime role's read use the index. The
    /// five- and six-argument writers are the ones an app from before this release calls, so it keeps auditing while its
    /// installation is upgraded. Each policy is made again, so an installation from before 0.0.1-alpha.2 gets the select and
    /// insert ones too. Every record carries the transaction that wrote it (<c>txid</c>): a drain reads the audit in that order,
    /// only up to the oldest transaction still running, so one that commits late is read late, never skipped. Added to an
    /// installation from before, its records take the upgrade's own transaction, so a drain reads them too, first.
    /// </summary>
    private static string Audit(string schema) => $"""
            -- Read as any isolated table is. Added to with the transaction's own scope, or none for an unscoped operation's
            -- record, which no tenant reads: forced, so the writer function's owner is held to it too.
            drop policy if exists levee_scope on {schema}.{AuditTable};
            create policy levee_scope on {schema}.{AuditTable} for select
              using ({schema}.levee_platform() or scope = nullif({schema}.levee_scope(), ''));
            drop policy if exists levee_audit_insert on {schema}.{AuditTable};
            create policy levee_audit_insert on {schema}.{AuditTable} for insert
              with check ({schema}.levee_platform() or scope is not distinct from nullif({schema}.levee_scope(), ''));
            create table if not exists {schema}.{AuditAggregateTable} (
              audit_id uuid not null references {schema}.{AuditTable} (id),
              scope text,
              root_schema text not null,
              root_table text not null,
              root_id text not null,
              primary key (audit_id, root_schema, root_table, root_id)
            );
            create index if not exists {AuditAggregateTable}_root on {schema}.{AuditAggregateTable} (root_id, root_table, root_schema);
            drop trigger if exists {AuditAggregateTable}_append_only on {schema}.{AuditAggregateTable};
            {AppendOnly($"{schema}.{AuditAggregateTable}", schema)}
            alter table {schema}.{AuditAggregateTable} enable row level security;
            alter table {schema}.{AuditAggregateTable} force row level security;
            drop policy if exists levee_scope on {schema}.{AuditAggregateTable};
            create policy levee_scope on {schema}.{AuditAggregateTable} for select
              using ({schema}.levee_platform() or scope = nullif({schema}.levee_scope(), ''));
            drop policy if exists levee_audit_insert on {schema}.{AuditAggregateTable};
            create policy levee_audit_insert on {schema}.{AuditAggregateTable} for insert
              with check ({schema}.levee_platform() or scope is not distinct from nullif({schema}.levee_scope(), ''));
            {Admit($"{schema}.{AuditAggregateTable}", schema, "select")}
            create table if not exists {schema}.{AuditPartTable} (
              audit_id uuid not null,
              seq integer not null,
              scope text,
              root_schema text not null,
              root_table text not null,
              root_id text not null,
              part_schema text not null,
              part_table text not null,
              part_id text not null,
              change text not null check (change in ('added', 'changed', 'removed')),
              changes jsonb not null,
              primary key (audit_id, seq),
              foreign key (audit_id, root_schema, root_table, root_id)
                references {schema}.{AuditAggregateTable} (audit_id, root_schema, root_table, root_id)
            );
            create index if not exists {AuditPartTable}_root on {schema}.{AuditPartTable} (root_id, root_table, root_schema);
            drop trigger if exists {AuditPartTable}_append_only on {schema}.{AuditPartTable};
            {AppendOnly($"{schema}.{AuditPartTable}", schema)}
            alter table {schema}.{AuditPartTable} enable row level security;
            alter table {schema}.{AuditPartTable} force row level security;
            drop policy if exists levee_scope on {schema}.{AuditPartTable};
            create policy levee_scope on {schema}.{AuditPartTable} for select
              using ({schema}.levee_platform() or scope = nullif({schema}.levee_scope(), ''));
            drop policy if exists levee_audit_insert on {schema}.{AuditPartTable};
            create policy levee_audit_insert on {schema}.{AuditPartTable} for insert
              with check ({schema}.levee_platform() or scope is not distinct from nullif({schema}.levee_scope(), ''));
            {Admit($"{schema}.{AuditPartTable}", schema, "select")}
            alter table {schema}.{AuditTable}
              add column if not exists result jsonb,
              add column if not exists subject_kind text,
              add column if not exists entry text,
              add column if not exists credential text,
              add column if not exists trace_id text,
              add column if not exists app_version text,
              add column if not exists events jsonb,
              add column if not exists http jsonb,
              add column if not exists txid xid8;
            -- The page and element a web says a write came from (0.0.1-alpha.6): null in every record from before, and in one
            -- no web sent. A column's definition alone, so no record is rewritten.
            alter table {schema}.{AuditTable} add column if not exists ui jsonb;
            -- The transaction that wrote each record from here: a column's definition alone, so no record from before is rewritten.
            -- Those keep no txid, and a drain from the beginning reads them first, by time, every one committed before this ran.
            alter table {schema}.{AuditTable} alter column txid set default pg_current_xact_id();
            create index if not exists {AuditTable}_txid on {schema}.{AuditTable} (txid, id);
            create index if not exists {AuditTable}_before_txid on {schema}.{AuditTable} (at, id) where txid is null;
            -- The aggregate's version as the write found it and left it: one aggregate's writes in the order they committed.
            alter table {schema}.{AuditAggregateTable}
              add column if not exists version_from bigint,
              add column if not exists version_to bigint;
            -- Each drain's own place in the audit: none of the runtime role's, granted to a drain's role alone (LeveeSchema.DrainGrants).
            create table if not exists {schema}.{EventCursorTable} (
              drain text primary key,
              txid xid8 not null default '0',
              id uuid not null default '00000000-0000-0000-0000-000000000000'
            );
            -- A drain from now skips what its starting snapshot saw committed; a batch in flight is delivered again, exactly, after a lost answer.
            alter table {schema}.{EventCursorTable}
              add column if not exists since pg_snapshot,
              add column if not exists phase text not null default 'txid' check (phase in ('before', 'txid')),
              add column if not exists before_at timestamptz not null default '-infinity',
              add column if not exists pending_at timestamptz,
              add column if not exists pending_txid xid8,
              add column if not exists pending_id uuid;
            -- What a drain rejected for good (a payload its receiver refuses whatever it's sent): skipped, kept here to read and send again by hand.
            create table if not exists {schema}.{EventRejectedTable} (
              drain text not null,
              event_id text not null,
              source text not null,
              reason text not null,
              at timestamptz not null default now(),
              event jsonb not null,
              primary key (drain, event_id)
            );
            -- The stamps beyond the first five are one object (p_facts), so a stamp a later release adds is a member, not a signature.
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb,
              p_facts jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$
                insert into {schema}.{AuditTable} (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
                    ui)
                  values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
                    p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui');
                insert into {schema}.{AuditAggregateTable} (audit_id, scope, root_schema, root_table, root_id, version_from, version_to)
                  select p_id, p_scope, a.root_schema, a.root_table, a.root_id, a.version_from, a.version_to
                  from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, version_from bigint, version_to bigint);
                insert into {schema}.{AuditPartTable} (audit_id, seq, scope, root_schema, root_table, root_id, part_schema, part_table, part_id, change, changes)
                  select p_id, p.seq, p_scope, a.root_schema, a.root_table, a.root_id, p.part_schema, p.part_table, p.part_id, p.change, p.changes
                  from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, parts jsonb)
                  cross join lateral jsonb_to_recordset(coalesce(a.parts, '[]'::jsonb))
                    as p(seq integer, part_schema text, part_table text, part_id text, change text, changes jsonb);
              $$;
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ select {schema}.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, p_aggregates, jsonb_build_object()) $$;
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ select {schema}.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, '[]'::jsonb) $$;
            -- Postgres grants a new function to PUBLIC: these run as the owner, so only the runtime role may call them.
            revoke all on function {schema}.levee_audit_write(uuid, text, text, text, jsonb) from public;
            revoke all on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb) from public;
            revoke all on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb), '
                  || '{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb), '
                  || '{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;

    private const string IdempotencyTable = "levee_idempotency";

    /// <summary>
    /// The keys retried writes are sent with, and the first result each one committed. The runtime role reaches them only
    /// through its functions, which read the transaction's own scope, so a key is claimed, a result replayed, and a
    /// process's keys released, only in the scope and for the subject that sent them.
    /// </summary>
    private static string Idempotency(string schema) => $"""
            create table if not exists {schema}.{IdempotencyTable} (
              scope text not null,
              subject text not null,
              operation text not null,
              key text not null,
              input_hash bytea not null,
              result text,
              expires_at timestamptz not null,
              primary key (scope, subject, operation, key)
            );
            create index if not exists {IdempotencyTable}_expires_at on {schema}.{IdempotencyTable} (expires_at);
            alter table {schema}.{IdempotencyTable} enable row level security;
            alter table {schema}.{IdempotencyTable} force row level security;
            drop policy if exists levee_idempotency_scope on {schema}.{IdempotencyTable};
            create policy levee_idempotency_scope on {schema}.{IdempotencyTable}
              using ({schema}.levee_platform() or scope = {schema}.levee_scope())
              with check (scope = {schema}.levee_scope());
            -- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
            -- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
            -- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
            -- result that may not be replayed (its contract declares a secret) isn't read, whatever was kept.
            drop function if exists {schema}.levee_idempotency_claim(text, text, text, bytea);
            create or replace function {schema}.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean)
              returns jsonb language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_scope text := {schema}.levee_scope();
              declare r record;
              begin
                loop
                  delete from {schema}.{IdempotencyTable} i
                    where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key
                      and i.expires_at <= clock_timestamp();
                  -- Until it commits it holds no lifetime: one counts from when its result is kept.
                  insert into {schema}.{IdempotencyTable} (scope, subject, operation, key, input_hash, expires_at)
                    values (v_scope, p_subject, p_operation, p_key, p_hash, 'infinity')
                    on conflict do nothing;
                  if found then
                    return jsonb_build_object('state', 'claimed');
                  end if;
                  -- One read of the row: its result only when it may be replayed.
                  select i.input_hash, case when p_replayable then i.result end as result into r from {schema}.{IdempotencyTable} i
                    where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key;
                  if found then
                    return case when r.input_hash <> p_hash then jsonb_build_object('state', 'mismatch')
                                when r.result is null then jsonb_build_object('state', 'replayed')
                                else jsonb_build_object('state', 'kept', 'result', r.result) end;
                  end if;
                end loop;
              end $$;
            -- The result the claimed key's request commits with, as the wire wrote it (text, so what jsonb refuses, a \u0000,
            -- is kept too), null when it isn't kept (it carries a secret, shown once); and the key's lifetime from now, the
            -- last thing before its commit. Without one, a process's step's: held until the process releases it.
            create or replace function {schema}.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ update {schema}.{IdempotencyTable} set result = p_result, expires_at = clock_timestamp() + p_lifetime
                    where scope = {schema}.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;
            create or replace function {schema}.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ update {schema}.{IdempotencyTable} set result = p_result, expires_at = 'infinity'
                    where scope = {schema}.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;
            -- The job tables whose processes' keys the sweep may release: the owner's to name (ProcessJobTable), as it installs
            -- Oxbow's tables, so the sweep reads no table the owner didn't.
            create table if not exists {schema}.levee_process_job_table (job_table regclass primary key);
            {DefaultJobTable(schema)}
            -- A process's keys, released once its job's row is gone: Oxbow may run a job again in any state it keeps, completed
            -- included. A process's key begins 'process', a unit separator (which no caller's key holds), its job table and its
            -- job's id. Read as the owner, so the runtime role reads nothing of the job table and is told nothing; refused
            -- rather than guessed when row-level security would hide a job from the owner, which would read as gone.
            create or replace function {schema}.levee_idempotency_sweep_processes(p_jobs regclass)
              returns void language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_table text;
              begin
                select n.nspname || '.' || c.relname into v_table from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                  where c.oid = p_jobs;
                if not exists (select 1 from {schema}.levee_process_job_table t where t.job_table = p_jobs) then
                  raise exception '% isn''t a job table the schema''s owner named for processes'' keys', v_table
                    using hint = 'Run LeveeSchema.ProcessJobTable(''' || v_table || ''') as the owner, after Oxbow''s tables.';
                end if;
                if pg_catalog.row_security_active(p_jobs) then
                  raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', v_table, current_user
                    using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
                end if;
                execute format('delete from {schema}.{IdempotencyTable} i where ({schema}.levee_platform() or i.scope = {schema}.levee_scope()) '
                  || 'and starts_with(i.key, $1) and not exists (select 1 from %s j where j.id = split_part(i.key, chr(31), 3)::bigint)', p_jobs)
                  using 'process' || chr(31) || v_table || chr(31);
              end $$;
            revoke all on function {schema}.levee_idempotency_claim(text, text, text, bytea, boolean) from public;
            revoke all on function {schema}.levee_idempotency_complete(text, text, text, text, interval) from public;
            revoke all on function {schema}.levee_idempotency_complete(text, text, text, text) from public;
            revoke all on function {schema}.levee_idempotency_sweep_processes(regclass) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_idempotency_claim(text, text, text, bytea, boolean), '
                  || '{schema}.levee_idempotency_complete(text, text, text, text, interval), '
                  || '{schema}.levee_idempotency_complete(text, text, text, text), '
                  || '{schema}.levee_idempotency_sweep_processes(regclass) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Oxbow's own job table, as <c>dotnet levee db schema --jobs</c> installs it, named where it's already there: what an
    /// upgrade of an installation with jobs, and a test's database with jobs, register however their tables were made.
    /// </summary>
    internal static string DefaultJobTable(string schema) => $"""
        do $levee$
        begin
          if to_regclass('public.oxbow_job') is not null and to_regclass('{schema}.levee_process_job_table') is not null then
            insert into {schema}.levee_process_job_table (job_table) values ('public.oxbow_job'::regclass) on conflict do nothing;
          end if;
        end $levee$;
        """;

    /// <summary>
    /// Names Oxbow's job table <paramref name="jobs"/> as one whose processes' keys Levee's sweep releases, once each job's
    /// row is gone: run by the owner after Oxbow's tables (<c>dotnet levee db schema --jobs</c> does; <see cref="Upgrade"/>
    /// names Oxbow's own where it's already there). The sweep reads no other table, and refuses one not named here, so a
    /// process's keys stay until it is.
    /// </summary>
    public static string ProcessJobTable(string jobs = "public.oxbow_job", string schema = "public")
    {
        Identifier(schema, nameof(schema));
        jobs = Relation(jobs, nameof(jobs));
        return $"insert into {schema}.levee_process_job_table (job_table) values ('{jobs}'::regclass) on conflict do nothing;";
    }

    /// <summary>
    /// Removes the keys whose lifetime has passed, every scope's: run by the owner, on a schedule of the app's own. A key
    /// past its lifetime is claimed afresh whether or not this has run; this only keeps the table small. A process's step's
    /// key has none: Levee's jobs sweep it once its process's job is gone.
    /// </summary>
    public static string SweepExpiredKeys(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        return $"""
            do $levee$
            begin
              perform set_config('levee.platform', 'on', true);
              delete from {schema}.{IdempotencyTable} where expires_at <= clock_timestamp();
            end $levee$;
            """;
    }

    /// <summary>
    /// Row-level security on <paramref name="table"/>: an operation sees and writes only rows whose <paramref name="column"/> is
    /// its scope; a platform operation, every row. Forced, so even the table's owner is held to it. <paramref name="schema"/>
    /// is where Levee's functions are. A policy over more than one column is written by hand over <c>levee_scope()</c>.
    /// </summary>
    public static string Isolation(string table, string column, string columnType = "text", string schema = "public") =>
        Isolated(table, column, columnType, schema, "select, insert, update, delete");

    /// <summary>
    /// Row-level security on <paramref name="table"/> by the scope's partition: an operation sees and writes only rows whose
    /// <paramref name="column"/> is the partition of its scope's key (what's before its first <c>:</c>, the whole key when it
    /// has none), so every subscope of one partition (a tenant's live and test modes) shares the rows; a platform operation,
    /// every row. Forced, as <see cref="Isolation"/> is, and checked as the app starts as any policy is.
    /// </summary>
    public static string PartitionIsolation(string table, string column, string columnType = "text", string schema = "public") =>
        Isolated(table, column, columnType, schema, "select, insert, update, delete", partition: true);

    private static string Isolated(string table, string column, string columnType, string schema, string privileges, bool partition = false)
    {
        Identifier(schema, nameof(schema));
        table = Relation(table, nameof(table));
        column = Quoted(column, nameof(column));
        var scope = partition ? $"split_part({schema}.levee_scope(), '{WorkScope.PartitionSeparator}', 1)" : $"{schema}.levee_scope()";
        return $"""
            alter table {table} enable row level security;
            alter table {table} force row level security;
            create policy levee_scope on {table}
              using ({schema}.levee_platform() or {column} = nullif({scope}, '')::{columnType})
              with check ({schema}.levee_platform() or {column} = nullif({scope}, '')::{columnType});
            {Admit(table, schema, privileges)}
            """;
    }

    /// <summary>
    /// Holds a child row's scope to its root's: a key from <paramref name="table"/>'s (<paramref name="key"/>,
    /// <paramref name="column"/>) to <paramref name="root"/>'s (<paramref name="rootKey"/>, <paramref name="column"/>), deleted
    /// with it, so a child under a root is always the root's scope and loads whenever it does. Beside the child table's own
    /// <see cref="Isolation"/> on <paramref name="column"/>, the same policy as its root's; both are checked as the app starts.
    /// The root gets the unique key it needs once, however many child tables it holds.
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
            begin
              if not exists (select 1 from pg_catalog.pg_constraint where conrelid = '{parent}'::regclass and conname = '{unique}') then
                alter table {parent} add constraint "{unique}" unique ({of}, {scope});
              end if;
            end $levee$;
            alter table {child} add constraint "{held}" foreign key ({own}, {scope}) references {parent} ({of}, {scope}) on delete cascade;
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
        return $"""
            alter table {table} enable row level security;
            alter table {table} force row level security;
            create policy levee_shared_read on {table} for select using (true);
            create policy levee_shared_write on {table} for all
              using ({schema}.levee_platform()) with check ({schema}.levee_platform());
            {Admit(table, schema, "select, insert, update, delete")}
            """;
    }

    /// <summary>
    /// The app's login roles (the runtime role, the jobs role, a drain's), made where they aren't, as logins with no
    /// password, and held where they are to what Levee's grants and the Host's start accept: no superuser, no bypassing
    /// row-level security, no making roles or databases, no replication. PUBLIC's defaults that reach the app's schema are
    /// revoked (<c>create</c> and <c>usage</c> on <c>public</c>, <c>temporary</c> on the database), so a login Levee's grants
    /// don't name can't use <c>public</c> through PUBLIC. Run before the grants, each deploy, safe to run again, by a role
    /// that makes roles: the owner, or a managed database's master. Each of PUBLIC's grants is revoked as the role that made it
    /// (the owner's as the owner), so where PUBLIC still holds one the role running this is that role, inherits it, or can
    /// <c>set role</c> to it (RDS's master granted the owner <c>with inherit false, set true</c>), and is refused naming the
    /// grant otherwise; where PUBLIC holds nothing there's nothing to revoke. Each role's password, or the hosting's own way in (an IAM token), is the Tool's to set
    /// from its secrets: Levee never holds one.
    /// </summary>
    public static string Roles(params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (roles.Length == 0)
        {
            throw new ArgumentException("Name the roles to make: the app's runtime role, and the jobs role with jobs.", nameof(roles));
        }
        foreach (var role in roles)
        {
            Identifier(role, nameof(roles));
        }
        // Each attribute changed only where it's wrong: naming one at all (nosuperuser, nobypassrls, noreplication) takes a
        // superuser on Postgres 15 and before, which a managed database's owner isn't, so a role already right is left alone.
        return string.Concat(roles.Distinct(StringComparer.Ordinal).Select(role => $"""
            do $levee$
            declare r record;
            begin
              if '{role}' in (current_user, ({PublicOwner}), ({DatabaseOwner})) then
                raise exception '{role} is the owner, or the role running Levee''s roles: the app''s roles own nothing.'
                  using hint = 'Fix: name the app''s runtime role and the jobs role, logins of their own, never the owner.';
              end if;
              select * into r from pg_catalog.pg_roles where rolname = '{role}';
              if not found then
                create role {role} login;
                return;
              end if;
              if not r.rolcanlogin then alter role {role} login; end if;
              if r.rolsuper then alter role {role} nosuperuser; end if;
              if r.rolbypassrls then alter role {role} nobypassrls; end if;
              if r.rolcreaterole then alter role {role} nocreaterole; end if;
              if r.rolcreatedb then alter role {role} nocreatedb; end if;
              if r.rolreplication then alter role {role} noreplication; end if;
            end $levee$;

            """))
            + RevokedFromPublic(
                "create and usage on schema public",
                "pg_catalog.pg_namespace o, pg_catalog.aclexplode(coalesce(o.nspacl, pg_catalog.acldefault('n', o.nspowner))) a where o.nspname = 'public' and a.grantee = 0 and a.privilege_type in ('CREATE', 'USAGE')",
                "revoke create, usage on schema public from public")
            + RevokedFromPublic(
                "temporary on the database",
                "pg_catalog.pg_database o, pg_catalog.aclexplode(coalesce(o.datacl, pg_catalog.acldefault('d', o.datdba))) a where o.datname = pg_catalog.current_database() and a.grantee = 0 and a.privilege_type = 'TEMPORARY'",
                "execute format('revoke temporary on database %I from public', pg_catalog.current_database())");
    }

    private const string PublicOwner = "select pg_catalog.pg_get_userbyid(nspowner) from pg_catalog.pg_namespace where nspname = 'public'";

    private const string DatabaseOwner = "select pg_catalog.pg_get_userbyid(datdba) from pg_catalog.pg_database where datname = pg_catalog.current_database()";

    /// <summary>
    /// A revoke from PUBLIC, as each role that granted what PUBLIC holds: Postgres takes back only the revoking role's own grants
    /// (a superuser's, the owner's), so anyone else's revoke is a warning that changes nothing, or refused outright when it holds
    /// nothing on the object. Each grantor's is revoked as that grantor, by <c>set role</c> for that revoke alone where it isn't
    /// the role running this, and what PUBLIC still holds after is refused, naming who granted it. <paramref name="held"/> is
    /// what PUBLIC holds, row by row with its grantor (<c>a.grantor</c>); where it holds nothing, nothing's revoked.
    /// </summary>
    private static string RevokedFromPublic(string what, string held, string revoke) => $"""
        do $levee$
        declare
          was text := pg_catalog.current_setting('role');
          me text := current_user;
          granted_by text;
          remaining text;
        begin
          for granted_by in select distinct pg_catalog.pg_get_userbyid(a.grantor) from {held} loop
            if granted_by = me then
              {revoke};
            else
              begin
                perform pg_catalog.set_config('role', granted_by, true);
                {revoke};
                perform pg_catalog.set_config('role', was, true);
              exception when insufficient_privilege then
                -- No set role to it: a role inheriting it revokes as it all the same.
                begin
                  {revoke};
                exception when insufficient_privilege then
                  null;
                end;
              end;
            end if;
          end loop;
          select pg_catalog.string_agg(distinct pg_catalog.quote_ident(pg_catalog.pg_get_userbyid(a.grantor)), ', ') into remaining from {held};
          if remaining is not null then
            raise exception 'PUBLIC still holds {what}, granted by %, and Postgres takes a grant back only as the role that made it, which % neither is nor can set role to.', remaining, me
              using hint = pg_catalog.format('Fix: grant %s to %I with inherit false, set true (the role that made each may), or revoke it as %s.', remaining, me, remaining);
          end if;
        end $levee$;

        """;

    /// <summary>
    /// The runtime role's grant on a table Levee has just put a policy on, once <see cref="Grants(string, string)"/> has named the role: a
    /// table is reachable by the app only once row-level security holds it, so one without a policy is never reachable.
    /// <paramref name="table"/> is as SQL names it, already checked: it's written into a string literal.
    /// </summary>
    private static string Admit(string table, string schema, string privileges) => $"""
        do $levee$
        declare runtime text;
        begin
          if to_regprocedure('{schema}.levee_runtime()') is null then return; end if;
          runtime := {schema}.levee_runtime();
          execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '{table}'::regclass), runtime);
          execute format('grant {privileges} on %s to %I', '{table}'::regclass, runtime);
          perform {schema}.levee_runtime_sequences('{table}'::regclass);
        end $levee$;
        """;

    /// <summary>
    /// What the app's runtime role may reach, run by the owner: exactly the tables row-level security holds, a policy of this
    /// installation's on each (<see cref="Isolation"/>, <see cref="Shared"/>), and nothing else. A table without one is unreachable, not
    /// refused later: whatever names it (an unmapped table, raw SQL, another schema) is denied by Postgres. It resets the
    /// role to that list (a grant of the role's from before, in any schema, is revoked) and names the role, so a table isolated afterwards,
    /// by a later migration, is granted as its policy is made. The audit it reads, and adds to only through
    /// <c>levee_audit_write</c>, at the transaction's time. Run before any grant of the app's own (Oxbow's, a table with a
    /// policy of its own), which it would revoke.
    /// </summary>
    public static string Grants(string role, string schema = "public") => Grants(role, schema, then: null);

    /// <param name="then">The grants of a package beside Levee (Oxbow's queue), run in the same statement after the tables'
    /// allow-list is checked and before what PUBLIC reaches is: both hold or neither does, standalone or inside a caller's
    /// transaction.</param>
    internal static string Grants(string role, string schema, string? then)
    {
        Identifier(role, nameof(role));
        Identifier(schema, nameof(schema));
        if (then?.Contains("$levee_then$", StringComparison.Ordinal) == true)
        {
            throw new ArgumentException("The grants to run after Levee's can't contain $levee_then$.", nameof(then));
        }
        // One statement, so all or nothing under any client: a refusal leaves the role, and its registration, as they were.
        return $"""
            do $levee$
            declare r record;
            declare t regclass;
            declare residue text;
            declare reached text;
            declare belongs text;
            begin
            {Reset(role, "the runtime role holds Levee's grants", "Levee's grants")}
              execute 'grant usage on schema {schema} to {role}';
              execute 'grant execute on function {schema}.levee_scope(), {schema}.levee_platform() to {role}';
              execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb) to {role}';
              -- An installation from before alpha.5 audits no aggregates until the owner upgrades it (LeveeSchema.Upgrade).
              if to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb)') is not null then
                execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb) to {role}';
              end if;
              if to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null then
                execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to {role}';
              end if;
              -- An installation from before alpha.3 has no idempotency keys until the owner adds them (LeveeSchema.Upgrade).
              if to_regprocedure('{schema}.levee_idempotency_claim(text, text, text, bytea, boolean)') is not null then
                execute 'grant execute on function {schema}.levee_idempotency_claim(text, text, text, bytea, boolean), '
                  || '{schema}.levee_idempotency_complete(text, text, text, text, interval) to {role}';
              end if;
              -- An installation from before alpha.5 keeps no process's keys until the owner upgrades it.
              if to_regprocedure('{schema}.levee_idempotency_sweep_processes(regclass)') is not null then
                execute 'grant execute on function {schema}.levee_idempotency_complete(text, text, text, text), '
                  || '{schema}.levee_idempotency_sweep_processes(regclass) to {role}';
              end if;
              -- An installation from before alpha.5.1 records no billed send until the owner upgrades it, and refuses one. Its
              -- record is read by the role and written only through the writers: its policies are its own, not an app table's.
              if to_regclass('{schema}.{BilledSendTable}') is not null then
                execute 'grant select on {schema}.{BilledSendTable} to {role}';
              end if;
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              -- alpha.6.1's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6.1 still records.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              -- An installation from before alpha.6.1 keeps no read until the owner upgrades it.
              if to_regprocedure('{schema}.levee_read_generations()') is not null then
                execute 'grant execute on function {schema}.levee_read_generations() to {role}';
              end if;
              -- alpha.6's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6 still records.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              execute $ddl$create or replace function {schema}.levee_runtime() returns text language sql immutable as $body$ select '{role}' $body$$ddl$;
              execute $ddl$create or replace function {schema}.levee_runtime_sequences(t regclass) returns void language plpgsql as $body$
                declare s regclass;
                begin
                  for s in select d.objid::regclass from pg_depend d join pg_class c on c.oid = d.objid
                           where c.relkind = 'S' and d.refobjid = t and d.deptype in ('a', 'i') loop
                    execute format('grant usage, select on sequence %s to %I', s, {schema}.levee_runtime());
                  end loop;
                end $body$$ddl$;
              -- This installation's policies only: each reads this schema's functions, so another installation's tables (and its
              -- audit) stay its own role's.
              for t in select distinct p.polrelid::regclass from pg_policy p
                       join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
                       where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write')
                         and d.refobjid in ('{schema}.levee_scope()'::regprocedure, '{schema}.levee_platform()'::regprocedure) loop
                execute format('grant usage on schema %I to {role}', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = t));
                execute format(case when t in ('{schema}.{AuditTable}'::regclass, to_regclass('{schema}.{AuditAggregateTable}'), to_regclass('{schema}.{AuditPartTable}'),
                                              to_regclass('{schema}.{BilledSendTable}')) then 'grant select on %s to {role}'
                                    else 'grant select, insert, update, delete on %s to {role}' end, t);
                perform {schema}.levee_runtime_sequences(t);
              end loop;
              -- What the role holds in effect, through itself, a role it belongs to, PUBLIC or ownership, against what each
              -- relation allows: an allow-list over the ACLs, so a privilege a later Postgres adds is refused, not missed.
              with held as (
                select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
                union all
                select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
              ), ours as (
                select distinct p.polrelid as oid from pg_policy p
                join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
                where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write')
                  and d.refobjid in ('{schema}.levee_scope()'::regprocedure, '{schema}.levee_platform()'::regprocedure)
              )
              select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
              join pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
                -- An extension's own relations (PostGIS's spatial_ref_sys, granted to PUBLIC) are the extension's, not the app's.
                and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (pg_has_role('{role}', c.relowner, 'member')
                  or exists (select 1 from held h
                    where h.oid = c.oid and (h.grantee = 0 or pg_has_role('{role}', h.grantee, 'member'))
                      and h.privilege_type <> all (case
                        -- Its audit and its billed sends: read, and added to through Levee's writers alone.
                        when c.oid in ('{schema}.{AuditTable}'::regclass, to_regclass('{schema}.{AuditAggregateTable}'), to_regclass('{schema}.{AuditPartTable}'),
                          to_regclass('{schema}.{BilledSendTable}')) then array['SELECT']
                        -- Its own tables: what row-level security holds (truncate, say, empties every scope's rows).
                        when c.oid in (select oid from ours) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
                        -- Their sequences: what an insert draws from.
                        when c.relkind = 'S' and exists (select 1 from pg_depend q where q.classid = 'pg_class'::regclass and q.objid = c.oid
                          and q.deptype in ('a', 'i') and q.refobjid in (select oid from ours)) then array['USAGE', 'SELECT']
                        -- Another's: nothing.
                        else array[]::text[] end)));
              if reached is not null then
                raise exception '{role} reaches more than this installation''s tables allow: %', reached
                  using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run Levee''s grants again.';
              end if;
            {(then is null ? "" : $"  execute $levee_then${then}$levee_then$;")}
              -- After the package's grants, which can give the role a schema it couldn't use before (Oxbow's, public).
            {Beyond(role, "Levee's grants")}
            end $levee$;
            """;
    }

    /// <summary>
    /// Resets <paramref name="role"/> to nothing before its grants are made, every kind of object Postgres keeps privileges on:
    /// what <c>pg_shdepend</c> records the role in an ACL of (tables and their columns, sequences, functions and procedures,
    /// schemas, the database, large objects, types, languages, foreign data, tablespaces, settings) is revoked, and the
    /// defaults that would grant it more. Refused, by name, with what fixes each: a role that rises above row-level security,
    /// makes roles or databases or streams the cluster, one it belongs to (which lends it everything that role holds), anything it owns (which no
    /// revoke takes back), and whatever another role granted it (which only that role can revoke). <paramref name="holds"/>
    /// and <paramref name="again"/> word the refusals: what the role holds, and what to run once it's fixed. Part of a
    /// <c>do</c> block that declares <c>r record</c>, <c>residue text</c> and <c>belongs text</c>.
    /// </summary>
    private static string Reset(string role, string holds, string again)
    {
        var then = $"Then run {again.Replace("'", "''", StringComparison.Ordinal)} again.";
        var and = $"{holds.Replace("'", "''", StringComparison.Ordinal)} and nothing else";
        return $"""
              -- What no grant gives and no revoke takes: a role above row-level security, one that makes roles or databases, or
              -- one that streams the whole cluster (pg_basebackup reads every table, past any policy).
              select string_agg(attribute, ', ') into residue from pg_roles x
                cross join lateral unnest(array[case when x.rolsuper then 'superuser' end, case when x.rolbypassrls then 'bypassrls' end,
                  case when x.rolcreaterole then 'createrole' end, case when x.rolcreatedb then 'createdb' end,
                  case when x.rolreplication then 'replication' end]) attribute
                where x.oid = '{role}'::regrole and attribute is not null;
              if residue is not null then
                raise exception '{role} is %, which no grant gives and no revoke takes back', residue
                  using hint = 'Fix: alter role {role} nosuperuser nobypassrls nocreaterole nocreatedb noreplication: {and}. {then}';
              end if;
              -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
              -- in any ACL: the role belongs to none.
              select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
              where m.member = '{role}'::regrole;
              if belongs is not null then
                raise exception '{role} belongs to %, and holds whatever that holds', belongs
                  using hint = 'Fix: revoke each from {role}: {and}. {then}';
              end if;
              -- What it owns, it may do anything with, granted or not: given to someone else, never revoked.
              select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
              where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'o'
                and d.dbid in (0, (select oid from pg_database where datname = current_database()));
              if residue is not null then
                raise exception '{role} owns %, and an owner does anything with what it owns, granted or not', residue
                  using hint = 'Fix: give what it owns to the role that owns the schema, as a superuser or a member of both: reassign owned by {role} to <owner>; {and}. {then}';
              end if;
              -- Everything granted to it, on every kind of object, as Postgres records it: each revoked, as the one granting runs it.
              for r in select d.classid, d.objid from pg_shdepend d
                       where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'a'
                         and d.dbid in (0, (select oid from pg_database where datname = current_database())) loop
                begin
                  if r.classid = 'pg_class'::regclass then
                    -- A table's columns go with it.
                    execute format('revoke all on %s from {role}', r.objid::regclass);
                  elsif r.classid = 'pg_proc'::regclass then
                    execute format('revoke all on routine %s from {role}', r.objid::regprocedure);
                  elsif r.classid = 'pg_namespace'::regclass then
                    execute format('revoke all on schema %I from {role}', (select nspname from pg_namespace where oid = r.objid));
                  elsif r.classid = 'pg_database'::regclass then
                    -- Connecting is the database's to allow, as it does for every role: only what makes things in it goes.
                    execute format('revoke create, temporary on database %I from {role}', (select datname from pg_database where oid = r.objid));
                  elsif r.classid = 'pg_largeobject'::regclass then
                    execute format('revoke all on large object %s from {role}', r.objid);
                  elsif r.classid = 'pg_type'::regclass then
                    execute format('revoke all on type %s from {role}', r.objid::regtype);
                  elsif r.classid = 'pg_language'::regclass then
                    execute format('revoke all on language %I from {role}', (select lanname from pg_language where oid = r.objid));
                  elsif r.classid = 'pg_foreign_data_wrapper'::regclass then
                    execute format('revoke all on foreign data wrapper %I from {role}', (select fdwname from pg_foreign_data_wrapper where oid = r.objid));
                  elsif r.classid = 'pg_foreign_server'::regclass then
                    execute format('revoke all on foreign server %I from {role}', (select srvname from pg_foreign_server where oid = r.objid));
                  elsif r.classid = 'pg_tablespace'::regclass then
                    execute format('revoke all on tablespace %I from {role}', (select spcname from pg_tablespace where oid = r.objid));
                  elsif r.classid = to_regclass('pg_catalog.pg_parameter_acl') then
                    execute format('revoke all on parameter %s from {role}', (select parname from pg_parameter_acl where oid = r.objid));
                  end if;
                exception when insufficient_privilege then null;
                end;
              end loop;
              for r in select distinct o.rolname as grantor, n.nspname, d.defaclobjtype from pg_default_acl d
                       join pg_roles o on o.oid = d.defaclrole
                       left join pg_namespace n on n.oid = d.defaclnamespace
                       cross join lateral aclexplode(d.defaclacl) g
                       where g.grantee = '{role}'::regrole and pg_has_role(d.defaclrole, 'member') loop
                execute format('alter default privileges for role %I %s revoke all on %s from {role}', r.grantor,
                  case when r.nspname is null then '' else format('in schema %I', r.nspname) end,
                  case r.defaclobjtype when 'r' then 'tables' when 'S' then 'sequences' when 'f' then 'functions' when 'T' then 'types' else 'schemas' end);
              end loop;
              -- What's left another role granted, which this one can't take back: named, so whoever granted it does. Connecting
              -- to the database, which every role needs, is left.
              select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
              where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'a'
                and d.dbid in (0, (select oid from pg_database where datname = current_database()))
                and not (d.classid = 'pg_database'::regclass and not exists (select 1 from pg_database b cross join lateral aclexplode(b.datacl) x
                  where b.oid = d.objid and x.grantee = '{role}'::regrole and x.privilege_type <> 'CONNECT'));
              if residue is not null then
                raise exception 'Levee can''t reset {role} to its allow-list: it still holds what another role granted on %', residue
                  using hint = 'Fix: as the role that granted each (its owner, or one granted it with grant option), revoke it from {role}; or alter default privileges ... revoke ... from {role}. {then}';
              end if;
            """;
    }

    /// <summary>
    /// What <paramref name="role"/> could still reach once its grants are made, through PUBLIC, apart from the tables each
    /// caller checks against its own list: a schema or the database it could make things in, a large object it could read,
    /// a setting it could change, or a function that runs as its owner in a schema it can use, any one a way past the role's
    /// allow-list. Postgres's
    /// default EXECUTE on an ordinary function, USAGE on a type or language, and CONNECT and TEMPORARY on the database are
    /// left: none reads or changes what the role isn't granted. Fails closed: anything else is refused, with its fix.
    /// </summary>
    private static string Beyond(string role, string again)
    {
        var then = $"Then run {again.Replace("'", "''", StringComparison.Ordinal)} again.";
        return $"""
              select string_agg(what, ', ') into reached from (
                select format('schema %I (create)', n.nspname) as what from pg_namespace n
                  where n.nspname <> 'information_schema' and n.nspname not like 'pg\_%' and has_schema_privilege('{role}', n.oid, 'CREATE')
                union all
                select format('database %I (create)', current_database()) where has_database_privilege('{role}', current_database(), 'CREATE')
                union all
                select format('large object %s', m.oid) from pg_largeobject_metadata m
                  where current_setting('lo_compat_privileges') = 'on' or exists (select 1 from aclexplode(m.lomacl) x where x.grantee = 0)
                union all
                -- A function that runs as its owner, which the role may call through PUBLIC: Levee's own are revoked from PUBLIC, and
                -- granted. One in a schema the role can't use it can't call, so an app's private schema is left.
                select format('function %s (security definer)', p.oid::regprocedure) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
                  where p.prosecdef and n.nspname <> 'information_schema' and n.nspname not like 'pg\_%'
                    and has_schema_privilege('{role}', n.oid, 'USAGE')
                    and not exists (select 1 from pg_depend e where e.classid = 'pg_proc'::regclass and e.objid = p.oid and e.deptype = 'e')
                    and (p.proacl is null or exists (select 1 from aclexplode(p.proacl) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
              ) beyond;
              if reached is null and to_regclass('pg_catalog.pg_parameter_acl') is not null then
                execute 'select string_agg(format(''setting %s'', a.parname), '', '') from pg_parameter_acl a cross join lateral aclexplode(a.paracl) x where x.grantee = 0'
                  into reached;
              end if;
              if reached is not null then
                raise exception '{role} reaches more than its grants allow, through PUBLIC: %', reached
                  using hint = 'Fix: as the owner of each, revoke it from PUBLIC (revoke create on schema public from public; revoke execute on function f() from public; revoke select on large object n from public), and grant what needs it to its role alone. {then}';
              end if;
            """;
    }

    /// <summary>
    /// What a drain's role may reach, run by the owner after <see cref="Grants(string, string)"/>: the audit and the aggregates it names, every
    /// scope's (a policy of their own, for this role alone), its place in it (<c>levee_event_cursor</c>) and what it rejected
    /// for good (<c>levee_event_rejected</c>), and nothing else. Like <see cref="Grants(string, string)"/>, it resets the role to that list
    /// (whatever it held from before, in any schema, is revoked), and refuses one that would still reach more, so it's run
    /// again on a role reused from an earlier setup. A role of its own, never the app's runtime role, which reads one scope at a
    /// time, nor the jobs role, which reaches none of the app's tables: a drain reads every scope's audit. It writes nothing of
    /// the app's and reads none of its tables.
    /// </summary>
    public static string DrainGrants(string role, string schema = "public")
    {
        Identifier(role, nameof(role));
        Identifier(schema, nameof(schema));
        // One statement, so all or nothing under any client: a refusal leaves the role as it was.
        return $"""
            do $levee$
            declare r record;
            declare residue text;
            declare reached text;
            declare belongs text;
            begin
              -- Asked only once the function exists: the expression is planned whole, so a missing function would fail it either way.
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                if {schema}.levee_runtime() = '{role}' then
                  raise exception '{role} is the app''s runtime role, which reads one scope at a time: a drain reads every scope''s audit'
                    using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
                end if;
              end if;
              -- The jobs role is the one the worker policy on Oxbow's own job table (the one Levee's enqueue trigger guards) names: it reaches
              -- the queue and none of the app's tables.
              if exists (select 1 from pg_policy p join pg_trigger t on t.tgrelid = p.polrelid and t.tgname = 'levee_oxbow_enqueue'
                         where p.polname = 'levee_oxbow_worker' and '{role}'::regrole = any(p.polroles)) then
                raise exception '{role} is the jobs role, which works the queue and reaches none of the app''s tables: a drain reads every scope''s audit'
                  using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
              end if;
            {Reset(role, "the drain's role holds the drain's grants", "the drain's grants")}
              execute 'grant usage on schema {schema} to {role}';
              execute 'grant select on {schema}.{AuditTable}, {schema}.{AuditAggregateTable} to {role}';
              execute 'grant select, insert, update on {schema}.{EventCursorTable} to {role}';
              execute 'grant select, insert on {schema}.{EventRejectedTable} to {role}';
              execute 'drop policy if exists levee_drain_{role} on {schema}.{AuditTable}';
              execute 'create policy levee_drain_{role} on {schema}.{AuditTable} for select to {role} using (true)';
              execute 'drop policy if exists levee_drain_{role} on {schema}.{AuditAggregateTable}';
              execute 'create policy levee_drain_{role} on {schema}.{AuditAggregateTable} for select to {role} using (true)';
              -- What the role holds in effect, through itself, a role it belongs to, PUBLIC or ownership, against the drain's list:
              -- an allow-list over the ACLs, as the runtime role's is.
              with held as (
                select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
                union all
                select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
              )
              select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
              join pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
                and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (pg_has_role('{role}', c.relowner, 'member')
                  or exists (select 1 from held h
                    where h.oid = c.oid and (h.grantee = 0 or pg_has_role('{role}', h.grantee, 'member'))
                      and h.privilege_type <> all (case
                        when c.oid in ('{schema}.{AuditTable}'::regclass, '{schema}.{AuditAggregateTable}'::regclass) then array['SELECT']
                        when c.oid = '{schema}.{EventCursorTable}'::regclass then array['SELECT', 'INSERT', 'UPDATE']
                        when c.oid = '{schema}.{EventRejectedTable}'::regclass then array['SELECT', 'INSERT']
                        else array[]::text[] end)));
              if reached is not null then
                raise exception '{role} reaches more than the drain''s tables allow: %', reached
                  using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run the drain''s grants again.';
              end if;
            {Beyond(role, "the drain's grants")}
            end $levee$;
            """;
    }

    /// <summary>Refuses every update and delete on <paramref name="table"/>, whoever asks.</summary>
    public static string AppendOnly(string table, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var trigger = Quoted(table[(table.LastIndexOf('.') + 1)..] + "_append_only", nameof(table));
        return $"create trigger {trigger} before update or delete on {relation} for each row execute function {schema}.levee_append_only();";
    }

    private static void Identifier(string name, string parameter)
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

public static class LeveeModelBuilderExtensions
{
    /// <summary>Maps the audit table. Its DDL is <see cref="LeveeSchema.Sql"/>, not the model's, so migrations leave it alone.</summary>
    public static ModelBuilder AddLeveeAudit(this ModelBuilder modelBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<LeveeAuditRecord>(e =>
        {
            e.ToTable(LeveeSchema.AuditTable, schema, t => t.ExcludeFromMigrations());
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).HasColumnName("id");
            e.Property(a => a.At).HasColumnName("at");
            e.Property(a => a.Scope).HasColumnName("scope");
            e.Property(a => a.Subject).HasColumnName("subject");
            e.Property(a => a.Operation).HasColumnName("operation");
            e.Property(a => a.Input).HasColumnName("input").HasColumnType("jsonb");
            e.Property(a => a.Result).HasColumnName("result").HasColumnType("jsonb");
            e.Property(a => a.SubjectKind).HasColumnName("subject_kind");
            e.Property(a => a.Entry).HasColumnName("entry");
            e.Property(a => a.Credential).HasColumnName("credential");
            e.Property(a => a.TraceId).HasColumnName("trace_id");
            e.Property(a => a.AppVersion).HasColumnName("app_version");
            e.Property(a => a.Events).HasColumnName("events").HasColumnType("jsonb");
        });
        return modelBuilder;
    }
}

public static class LeveeMigrationBuilderExtensions
{
    /// <summary>
    /// In the app's first migration: <see cref="LeveeSchema.Create"/>, whether or not the database has Levee's schema already
    /// (<c>dotnet levee dev</c> makes it before the app has a migration).
    /// </summary>
    public static MigrationBuilder AddLeveeSchema(this MigrationBuilder migrationBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Create(schema));
        return migrationBuilder;
    }

    /// <summary>For an installation from an earlier release: <see cref="LeveeSchema.Upgrade"/>.</summary>
    public static MigrationBuilder UpgradeLeveeSchema(this MigrationBuilder migrationBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Upgrade(schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.Isolation"/>.</summary>
    public static MigrationBuilder EnableScopeIsolation(this MigrationBuilder migrationBuilder, string table, string column, string columnType = "text",
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Isolation(table, column, columnType, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.PartitionIsolation"/>: <paramref name="table"/> shared by every subscope of the partition its
    /// <paramref name="column"/> names (a tenant's connections, read in its live and test modes alike).
    /// </summary>
    public static MigrationBuilder EnableScopePartitionIsolation(this MigrationBuilder migrationBuilder, string table, string column, string columnType = "text",
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.PartitionIsolation(table, column, columnType, schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates a child table, after its isolation: see <see cref="LeveeSchema.ChildOf"/>.</summary>
    public static MigrationBuilder HoldChildToRoot(this MigrationBuilder migrationBuilder, string table, string key, string root, string rootKey, string column)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ChildOf(table, key, root, rootKey, column));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.Shared"/>.</summary>
    public static MigrationBuilder ShareAcrossScopes(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Shared(table, schema));
        return migrationBuilder;
    }

    public static MigrationBuilder MakeAppendOnly(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.AppendOnly(table, schema));
        return migrationBuilder;
    }
}
