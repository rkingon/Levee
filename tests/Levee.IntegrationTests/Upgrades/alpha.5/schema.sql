-- Levee: scope functions and the audit
create function public.levee_scope() returns text language sql stable
  as $$ select coalesce(current_setting('levee.scope', true), '') $$;
create function public.levee_platform() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.platform', true), '') = 'on' $$;
create function public.levee_append_only() returns trigger language plpgsql
  as $$ begin raise exception '% is append-only', tg_table_name; end $$;

create table public.levee_audit (
  id uuid primary key,
  at timestamptz not null,
  scope text,
  subject text not null,
  operation text not null,
  input jsonb not null
);
create index levee_audit_scope_at on public.levee_audit (scope, at);
create trigger "levee_audit_append_only" before update or delete on "public"."levee_audit" for each row execute function public.levee_append_only();
alter table public.levee_audit enable row level security;
alter table public.levee_audit force row level security;
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_audit'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_audit'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_audit'::regclass);
end $levee$;
create table if not exists public.levee_idempotency (
  scope text not null,
  subject text not null,
  operation text not null,
  key text not null,
  input_hash bytea not null,
  result text,
  expires_at timestamptz not null,
  primary key (scope, subject, operation, key)
);
create index if not exists levee_idempotency_expires_at on public.levee_idempotency (expires_at);
alter table public.levee_idempotency enable row level security;
alter table public.levee_idempotency force row level security;
drop policy if exists levee_idempotency_scope on public.levee_idempotency;
create policy levee_idempotency_scope on public.levee_idempotency
  using (public.levee_platform() or scope = public.levee_scope())
  with check (scope = public.levee_scope());
-- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
-- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
-- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
-- result that may not be replayed (its contract declares a secret) isn't read, whatever was kept.
drop function if exists public.levee_idempotency_claim(text, text, text, bytea);
create or replace function public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_scope();
  declare r record;
  begin
    loop
      delete from public.levee_idempotency i
        where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key
          and i.expires_at <= clock_timestamp();
      -- Until it commits it holds no lifetime: one counts from when its result is kept.
      insert into public.levee_idempotency (scope, subject, operation, key, input_hash, expires_at)
        values (v_scope, p_subject, p_operation, p_key, p_hash, 'infinity')
        on conflict do nothing;
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
      -- One read of the row: its result only when it may be replayed.
      select i.input_hash, case when p_replayable then i.result end as result into r from public.levee_idempotency i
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
create or replace function public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ update public.levee_idempotency set result = p_result, expires_at = clock_timestamp() + p_lifetime
        where scope = public.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;
create or replace function public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ update public.levee_idempotency set result = p_result, expires_at = 'infinity'
        where scope = public.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;
-- The job tables whose processes' keys the sweep may release: the owner's to name (ProcessJobTable), as it installs
-- Oxbow's tables, so the sweep reads no table the owner didn't.
create table if not exists public.levee_process_job_table (job_table regclass primary key);
do $levee$
begin
  if to_regclass('public.oxbow_job') is not null and to_regclass('public.levee_process_job_table') is not null then
    insert into public.levee_process_job_table (job_table) values ('public.oxbow_job'::regclass) on conflict do nothing;
  end if;
end $levee$;
-- A process's keys, released once its job's row is gone: Oxbow may run a job again in any state it keeps, completed
-- included. A process's key begins 'process', a unit separator (which no caller's key holds), its job table and its
-- job's id. Read as the owner, so the runtime role reads nothing of the job table and is told nothing; refused
-- rather than guessed when row-level security would hide a job from the owner, which would read as gone.
create or replace function public.levee_idempotency_sweep_processes(p_jobs regclass)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_table text;
  begin
    select n.nspname || '.' || c.relname into v_table from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = p_jobs;
    if not exists (select 1 from public.levee_process_job_table t where t.job_table = p_jobs) then
      raise exception '% isn''t a job table the schema''s owner named for processes'' keys', v_table
        using hint = 'Run LeveeSchema.ProcessJobTable(''' || v_table || ''') as the owner, after Oxbow''s tables.';
    end if;
    if pg_catalog.row_security_active(p_jobs) then
      raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', v_table, current_user
        using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
    end if;
    execute format('delete from public.levee_idempotency i where (public.levee_platform() or i.scope = public.levee_scope()) '
      || 'and starts_with(i.key, $1) and not exists (select 1 from %s j where j.id = split_part(i.key, chr(31), 3)::bigint)', p_jobs)
      using 'process' || chr(31) || v_table || chr(31);
  end $$;
revoke all on function public.levee_idempotency_claim(text, text, text, bytea, boolean) from public;
revoke all on function public.levee_idempotency_complete(text, text, text, text, interval) from public;
revoke all on function public.levee_idempotency_complete(text, text, text, text) from public;
revoke all on function public.levee_idempotency_sweep_processes(regclass) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_idempotency_claim(text, text, text, bytea, boolean), '
      || 'public.levee_idempotency_complete(text, text, text, text, interval), '
      || 'public.levee_idempotency_complete(text, text, text, text), '
      || 'public.levee_idempotency_sweep_processes(regclass) to %I', public.levee_runtime());
  end if;
end $levee$;
-- Read as any isolated table is. Added to with the transaction's own scope, or none for an unscoped operation's
-- record, which no tenant reads: forced, so the writer function's owner is held to it too.
drop policy if exists levee_scope on public.levee_audit;
create policy levee_scope on public.levee_audit for select
  using (public.levee_platform() or scope = nullif(public.levee_scope(), ''));
drop policy if exists levee_audit_insert on public.levee_audit;
create policy levee_audit_insert on public.levee_audit for insert
  with check (public.levee_platform() or scope is not distinct from nullif(public.levee_scope(), ''));
create table if not exists public.levee_audit_aggregate (
  audit_id uuid not null references public.levee_audit (id),
  scope text,
  root_schema text not null,
  root_table text not null,
  root_id text not null,
  primary key (audit_id, root_schema, root_table, root_id)
);
create index if not exists levee_audit_aggregate_root on public.levee_audit_aggregate (root_id, root_table, root_schema);
drop trigger if exists levee_audit_aggregate_append_only on public.levee_audit_aggregate;
create trigger "levee_audit_aggregate_append_only" before update or delete on "public"."levee_audit_aggregate" for each row execute function public.levee_append_only();
alter table public.levee_audit_aggregate enable row level security;
alter table public.levee_audit_aggregate force row level security;
drop policy if exists levee_scope on public.levee_audit_aggregate;
create policy levee_scope on public.levee_audit_aggregate for select
  using (public.levee_platform() or scope = nullif(public.levee_scope(), ''));
drop policy if exists levee_audit_insert on public.levee_audit_aggregate;
create policy levee_audit_insert on public.levee_audit_aggregate for insert
  with check (public.levee_platform() or scope is not distinct from nullif(public.levee_scope(), ''));
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_audit_aggregate'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_audit_aggregate'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_audit_aggregate'::regclass);
end $levee$;
create table if not exists public.levee_audit_part (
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
    references public.levee_audit_aggregate (audit_id, root_schema, root_table, root_id)
);
create index if not exists levee_audit_part_root on public.levee_audit_part (root_id, root_table, root_schema);
drop trigger if exists levee_audit_part_append_only on public.levee_audit_part;
create trigger "levee_audit_part_append_only" before update or delete on "public"."levee_audit_part" for each row execute function public.levee_append_only();
alter table public.levee_audit_part enable row level security;
alter table public.levee_audit_part force row level security;
drop policy if exists levee_scope on public.levee_audit_part;
create policy levee_scope on public.levee_audit_part for select
  using (public.levee_platform() or scope = nullif(public.levee_scope(), ''));
drop policy if exists levee_audit_insert on public.levee_audit_part;
create policy levee_audit_insert on public.levee_audit_part for insert
  with check (public.levee_platform() or scope is not distinct from nullif(public.levee_scope(), ''));
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_audit_part'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_audit_part'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_audit_part'::regclass);
end $levee$;
alter table public.levee_audit
  add column if not exists result jsonb,
  add column if not exists subject_kind text,
  add column if not exists entry text,
  add column if not exists credential text,
  add column if not exists trace_id text,
  add column if not exists app_version text,
  add column if not exists events jsonb,
  add column if not exists http jsonb,
  add column if not exists txid xid8;
-- The transaction that wrote each record from here: a column's definition alone, so no record from before is rewritten.
-- Those keep no txid, and a drain from the beginning reads them first, by time, every one committed before this ran.
alter table public.levee_audit alter column txid set default pg_current_xact_id();
create index if not exists levee_audit_txid on public.levee_audit (txid, id);
create index if not exists levee_audit_before_txid on public.levee_audit (at, id) where txid is null;
-- The aggregate's version as the write found it and left it: one aggregate's writes in the order they committed.
alter table public.levee_audit_aggregate
  add column if not exists version_from bigint,
  add column if not exists version_to bigint;
-- Each drain's own place in the audit: none of the runtime role's, granted to a drain's role alone (LeveeSchema.DrainGrants).
create table if not exists public.levee_event_cursor (
  drain text primary key,
  txid xid8 not null default '0',
  id uuid not null default '00000000-0000-0000-0000-000000000000'
);
-- A drain from now skips what its starting snapshot saw committed; a batch in flight is delivered again, exactly, after a lost answer.
alter table public.levee_event_cursor
  add column if not exists since pg_snapshot,
  add column if not exists phase text not null default 'txid' check (phase in ('before', 'txid')),
  add column if not exists before_at timestamptz not null default '-infinity',
  add column if not exists pending_at timestamptz,
  add column if not exists pending_txid xid8,
  add column if not exists pending_id uuid;
-- What a drain rejected for good (a payload its receiver refuses whatever it's sent): skipped, kept here to read and send again by hand.
create table if not exists public.levee_event_rejected (
  drain text not null,
  event_id text not null,
  source text not null,
  reason text not null,
  at timestamptz not null default now(),
  event jsonb not null,
  primary key (drain, event_id)
);
-- The stamps beyond the first five are one object (p_facts), so a stamp a later release adds is a member, not a signature.
create or replace function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb,
  p_facts jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$
    insert into public.levee_audit (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http)
      values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
        p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http');
    insert into public.levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id, version_from, version_to)
      select p_id, p_scope, a.root_schema, a.root_table, a.root_id, a.version_from, a.version_to
      from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, version_from bigint, version_to bigint);
    insert into public.levee_audit_part (audit_id, seq, scope, root_schema, root_table, root_id, part_schema, part_table, part_id, change, changes)
      select p_id, p.seq, p_scope, a.root_schema, a.root_table, a.root_id, p.part_schema, p.part_table, p.part_id, p.change, p.changes
      from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, parts jsonb)
      cross join lateral jsonb_to_recordset(coalesce(a.parts, '[]'::jsonb))
        as p(seq integer, part_schema text, part_table text, part_id text, change text, changes jsonb);
  $$;
create or replace function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, p_aggregates, jsonb_build_object()) $$;
create or replace function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, '[]'::jsonb) $$;
-- Postgres grants a new function to PUBLIC: these run as the owner, so only the runtime role may call them.
revoke all on function public.levee_audit_write(uuid, text, text, text, jsonb) from public;
revoke all on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb) from public;
revoke all on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb), '
      || 'public.levee_audit_write(uuid, text, text, text, jsonb, jsonb), '
      || 'public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to %I', public.levee_runtime());
  end if;
end $levee$;
