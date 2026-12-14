namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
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
            -- The third-party client a delegate's write was made through, beside the member it acted for (0.9.1).
            alter table {schema}.{AuditTable} add column if not exists client text;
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
            -- A drain's pass (0.11.0): the snapshot it reads up to, the last record it delivered and its batch in flight. What
            -- commits past a transaction still running is read without waiting for it, and that transaction's records once it
            -- commits. txid, id and since move only as a pass ends, so they stay what a worker from before reads by.
            alter table {schema}.{EventCursorTable}
              add column if not exists pass pg_snapshot,
              add column if not exists pass_txid xid8,
              add column if not exists pass_id uuid,
              add column if not exists pass_pending_txid xid8,
              add column if not exists pass_pending_id uuid;
            -- A pass's place and its batch in flight each a record's (txid, id), and neither without the pass's snapshot: a pass
            -- cleared by hand is cleared whole, or not at all.
            do $levee$
            begin
              if not exists (select 1 from pg_constraint c where c.conrelid = '{schema}.{EventCursorTable}'::regclass and c.conname = 'levee_event_cursor_pass') then
                alter table {schema}.{EventCursorTable} add constraint levee_event_cursor_pass
                  check ((pass_txid is null) = (pass_id is null) and (pass_pending_txid is null) = (pass_pending_id is null)
                    and (pass is not null or (pass_txid is null and pass_pending_txid is null)));
              end if;
            end $levee$;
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
            -- The parent a member's write at its level changed (0.10.0), from the pin alone, never the input: its scope is no one's.
            alter table {schema}.{AuditTable} add column if not exists parent text;
            -- The holder the write held inside its scope, and whether it reached every holder's (0.17.0): its transaction's own, never the input's.
            {HeldRecord(schema, AuditTable)}
            {HeldRecord(schema, AuditAggregateTable)}
            {HeldRecord(schema, AuditPartTable)}
            -- The stamps beyond the first five are one object (p_facts), so a stamp a later release adds is a member, not a signature.
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb,
              p_facts jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$
                insert into {schema}.{AuditTable} (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
                    ui, parent, client)
                  values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
                    p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui',
                    nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), p_facts->>'client');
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
}
