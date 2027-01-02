
namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    internal const string IdempotencyTable = "levee_idempotency";

    /// <summary>
    /// The keys retried writes are sent with, and the first result each one committed. The runtime role reaches them only
    /// through its functions, which read the transaction's own scope, so a key is claimed, a result replayed, and a
    /// process's keys released, only in the scope and for the subject that sent them.
    /// </summary>
    private static string Idempotency(string schema) => LedgerKeys(schema) + "\n" + $"""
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
            -- The parent the claim's transaction read its parent's rows as (0.0.1-alpha.6.3): an answer kept under one isn't
            -- replayed to a retry that reads as another, since the partition has moved between them.
            alter table {schema}.{IdempotencyTable} add column if not exists parent text;
            -- The holder the claim's transaction held (0.17.0), part of the key: one holder's answer is never another's. A key
            -- claimed before is held by none, and so replays to the caller holding none that claimed it.
            alter table {schema}.{IdempotencyTable} add column if not exists holder text not null default '';
            -- Whether it reached every holder's rows (Holders.Any), so an answer isn't replayed to a retry reaching only its own.
            alter table {schema}.{IdempotencyTable} add column if not exists every_holder boolean not null default false;
            {LedgerKeyColumns(schema, IdempotencyTable, "scope", "subject", "operation", "key", "holder")}
            -- Keyed by the whole key's ledger_key alone (0.17.2): an earlier key, the holder's whole (0.17.0) or its holder_key
            -- (0.17.1), is replaced by it at once, never by another between them.
            do $levee$
            declare v_key name;
            begin
              select c.conname into v_key from pg_catalog.pg_constraint c
                where c.conrelid = '{schema}.{IdempotencyTable}'::regclass and c.contype = 'p'
                  and c.conkey <> array[(select a.attnum from pg_catalog.pg_attribute a where a.attrelid = c.conrelid and a.attname = 'ledger_key')];
              if v_key is not null then
                execute format('alter table {schema}.{IdempotencyTable} drop constraint %I, add primary key (ledger_key)', v_key);
              end if;
            end $levee$;
            alter table {schema}.{IdempotencyTable} enable row level security;
            alter table {schema}.{IdempotencyTable} force row level security;
            drop policy if exists levee_idempotency_scope on {schema}.{IdempotencyTable};
            create policy levee_idempotency_scope on {schema}.{IdempotencyTable}
              using ({Platform(schema)} or scope = (select {schema}.levee_scope()))
              with check (scope = (select {schema}.levee_scope()));
            -- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
            -- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
            -- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
            -- result that may not be replayed (its contract declares a secret, or it was kept under another parent or another reach of holders) isn't read, whatever was kept.
            drop function if exists {schema}.levee_idempotency_claim(text, text, text, bytea);
            create or replace function {schema}.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean)
              returns jsonb language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_scope text := {schema}.levee_scope();
              declare v_holder text := {schema}.levee_holder();
              declare v_ledger_key bytea := {schema}.levee_ledger_key(v_scope, p_subject, p_operation, p_key, v_holder);
              declare r record;
              begin
                loop
                  delete from {schema}.{IdempotencyTable} i
                    where i.ledger_key = v_ledger_key and i.scope = v_scope and i.holder = v_holder and i.subject = p_subject and i.operation = p_operation and i.key = p_key
                      and i.expires_at <= clock_timestamp();
                  -- Until it commits it holds no lifetime: one counts from when its result is kept.
                  insert into {schema}.{IdempotencyTable} (scope, holder, subject, operation, key, input_hash, expires_at, parent, every_holder)
                    values (v_scope, v_holder, p_subject, p_operation, p_key, p_hash, 'infinity', {schema}.levee_parent(), {schema}.levee_holders_any())
                    on conflict do nothing;
                  if found then
                    return jsonb_build_object('state', 'claimed');
                  end if;
                  -- One read of the row: its result only when it may be replayed. Another key's row under this one's ledger_key
                  -- (two keys of one SHA-256) isn't read, so the insert below refuses it.
                  select i.input_hash, case when p_replayable and i.parent is not distinct from {schema}.levee_parent()
                    and i.every_holder = {schema}.levee_holders_any() then i.result end as result
                    into r from {schema}.{IdempotencyTable} i
                    where i.ledger_key = v_ledger_key and i.scope = v_scope and i.holder = v_holder and i.subject = p_subject and i.operation = p_operation and i.key = p_key;
                  if found then
                    return case when r.input_hash <> p_hash then jsonb_build_object('state', 'mismatch')
                                when r.result is null then jsonb_build_object('state', 'replayed')
                                else jsonb_build_object('state', 'kept', 'result', r.result) end;
                  end if;
                  -- Neither inserted nor read: gone since (swept, or rolled back), so claimed again, or another key's, refused.
                  insert into {schema}.{IdempotencyTable} as i (scope, holder, subject, operation, key, input_hash, expires_at, parent, every_holder)
                    values (v_scope, v_holder, p_subject, p_operation, p_key, p_hash, 'infinity', {schema}.levee_parent(), {schema}.levee_holders_any())
                    on conflict (ledger_key) do update set ledger_key = excluded.ledger_key
                      where {schema}.levee_ledger_taken((i.scope, i.holder, i.subject, i.operation, i.key) is distinct from (excluded.scope, excluded.holder, excluded.subject, excluded.operation, excluded.key),
                        format('Idempotency key %s is held under another key with the same ledger key', p_key));
                  if found then
                    return jsonb_build_object('state', 'claimed');
                  end if;
                end loop;
              end $$;
            -- The result the claimed key's request commits with, as the wire wrote it (text, so what jsonb refuses, a \u0000,
            -- is kept too), null when it isn't kept (it carries a secret, shown once); and the key's lifetime from now, the
            -- last thing before its commit. Without one, a process's step's: held until the process releases it.
            create or replace function {schema}.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ update {schema}.{IdempotencyTable} set result = p_result, expires_at = clock_timestamp() + p_lifetime
                    where ledger_key = {schema}.levee_ledger_key({schema}.levee_scope(), p_subject, p_operation, p_key, {schema}.levee_holder())
                      and scope = {schema}.levee_scope() and holder = {schema}.levee_holder() and subject = p_subject and operation = p_operation and key = p_key $$;
            create or replace function {schema}.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ update {schema}.{IdempotencyTable} set result = p_result, expires_at = 'infinity'
                    where ledger_key = {schema}.levee_ledger_key({schema}.levee_scope(), p_subject, p_operation, p_key, {schema}.levee_holder())
                      and scope = {schema}.levee_scope() and holder = {schema}.levee_holder() and subject = p_subject and operation = p_operation and key = p_key $$;
            -- The job tables whose processes' keys the sweep may release: the owner's to name (ProcessJobTable), as it installs
            -- Oxbow's tables, so the sweep reads no table the owner didn't.
            create table if not exists {schema}.levee_process_job_table (job_table regclass primary key);
            {DefaultJobTable(schema)}
            -- A process's keys, released once its job's row is gone: Oxbow may run a job again in any state it keeps, completed
            -- included. A process's key begins 'process', a unit separator (which no caller's key holds), its job table and its
            -- job's id. Read as the owner, so the runtime role reads nothing of the job table and is told nothing; refused
            -- rather than guessed when row-level security would hide a job from the owner, which would read as gone. Every
            -- key past its lifetime goes with them (0.8.0), so an app whose processes work a queue runs no sweep of its own.
            create or replace function {schema}.levee_idempotency_sweep_processes(p_jobs regclass)
              returns void language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_table text;
              declare v_now timestamptz := clock_timestamp();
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
                delete from {schema}.{IdempotencyTable} i
                  where ({schema}.levee_platform() or i.scope = {schema}.levee_scope()) and i.expires_at <= v_now;
                -- Quotas' windows long ended (0.9.0), where the schema keeps any and this function's owner may remove them.
                if to_regclass('{schema}.levee_quota') is not null and has_table_privilege('{schema}.levee_quota', 'delete') then
                  delete from {schema}.levee_quota q where q.expires_at <= v_now;
                end if;
                -- Invitations long ended go with them, where the schema keeps any, and once markers past their keeping.
                if {schema}.levee_platform() and to_regprocedure('{schema}.levee_invitation_sweep()') is not null then
                  perform {schema}.levee_invitation_sweep();
                end if;
                if {schema}.levee_platform() and to_regprocedure('{schema}.levee_once_sweep(regclass)') is not null then
                  perform {schema}.levee_once_sweep(p_jobs);
                end if;
                -- Consents no one decided on, and attempts, past their lifetime (0.21.0).
                if {schema}.levee_platform() and to_regprocedure('{schema}.levee_oauth_sweep()') is not null then
                  perform {schema}.levee_oauth_sweep();
                end if;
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
    /// What the ledgers' unique keys hold of a row's whole key (0.17.2), the idempotency keys' and the once markers' alike: the
    /// SHA-256 of its five parts in turn, each as a tag (a null's apart from any text's) and its own SHA-256, so no two keys
    /// meet but by a collision of SHA-256, and an entry of 32 bytes holds a key of any length. Every writer still compares the
    /// key whole. A writer whose insert met a row it then couldn't read inserts again, its ON CONFLICT ... WHERE calling
    /// <c>levee_ledger_taken</c> on the row: one of another key, row-level security's to hide (another scope's), is refused there
    /// or by its policies, whichever Postgres checks first, so the writer never loops on it nor takes it.
    /// </summary>
    private static string LedgerKeys(string schema) => $"""
            create or replace function {schema}.levee_ledger_key(p_1 text, p_2 text, p_3 text, p_4 text, p_5 text) returns bytea language sql stable
              as $$ select sha256(string_agg(case when p is null then decode('00', 'hex') else decode('01', 'hex') || sha256(convert_to(p, pg_catalog.getdatabaseencoding())) end, ''::bytea order by n))
                    from (values (1, p_1), (2, p_2), (3, p_3), (4, p_4), (5, p_5)) u(n, p) $$;
            create or replace function {schema}.levee_ledger_taken(p_other boolean, p_message text) returns boolean language plpgsql
              as $$ begin if p_other then raise exception '%', p_message; end if; return false; end $$;
            revoke all on function {schema}.levee_ledger_key(text, text, text, text, text), {schema}.levee_ledger_taken(boolean, text) from public;
            """;

    /// <summary>
    /// Oxbow's own job table, as <c>dotnet levee db schema --jobs</c> installs it, named where it's already there: what an
    /// upgrade of an installation with jobs, and a test's database with jobs, register however their tables were made.
    /// </summary>
    internal static string DefaultJobTable(string schema) => $"""
        do $levee$
        begin
          -- Looked up only where its role may: once LeveeSchema.Roles has taken PUBLIC's usage of public away, a schema's
          -- owner that holds none of its own is refused by a name looked up there, not told it isn't there.
          if exists (select 1 from pg_catalog.pg_namespace where nspname = 'public') and pg_catalog.has_schema_privilege('public', 'usage') then
            if to_regclass('public.oxbow_job') is not null and to_regclass('{schema}.levee_process_job_table') is not null then
              insert into {schema}.levee_process_job_table (job_table) values ('public.oxbow_job'::regclass) on conflict do nothing;
            end if;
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
    /// Removes the keys whose lifetime has passed, every scope's, the once markers past their keeping that no job's end still
    /// waits on, the consents no one decided on and attempts past their lifetime, and a kept table's rows of an ended partition
    /// past the period it's kept for (<see cref="KeepAfterEnding"/>), run by the owner: for an app no process of which works a
    /// queue, on a schedule of its own, since Levee's jobs sweep them every few minutes wherever one does. A table whose rows it
    /// can't remove is a warning, with why and the fix, and the rest go on. A key past its lifetime is claimed afresh whether or
    /// not this has run; this only keeps the table small.
    /// </summary>
    public static string SweepExpiredKeys(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        return $"""
            do $levee$
            declare uncleared record;
            begin
              perform set_config('levee.platform', 'on', true);
              delete from {schema}.{IdempotencyTable} where expires_at <= clock_timestamp();
              if to_regclass('{schema}.levee_quota') is not null then
                delete from {schema}.levee_quota where expires_at <= clock_timestamp();
              end if;
              if to_regprocedure('{schema}.levee_once_sweep(regclass)') is not null then
                perform {schema}.levee_once_sweep(null);
              end if;
              if to_regprocedure('{schema}.levee_oauth_sweep()') is not null then
                perform {schema}.levee_oauth_sweep();
              end if;
              if to_regprocedure('{KeptSweepFunction(schema)}') is not null then
                for uncleared in select * from {KeptSweepFunction(schema)} loop
                  raise warning '{KeptUnclearedMessage}', uncleared.o_table, uncleared.o_problem using hint = '{KeptUnclearedFix}';
                end loop;
              end if;
            end $levee$;
            """;
    }
}
