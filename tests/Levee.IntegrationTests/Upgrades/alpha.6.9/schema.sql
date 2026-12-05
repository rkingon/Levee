-- Levee: scope functions and the audit
create or replace function public.levee_scope() returns text language sql stable
  as $$ select coalesce(current_setting('levee.scope', true), '') $$;
create or replace function public.levee_platform() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.platform', true), '') = 'on' $$;
create or replace function public.levee_append_only() returns trigger language plpgsql
  as $$ begin raise exception '% is append-only', tg_table_name; end $$;

create table if not exists public.levee_audit (
  id uuid primary key,
  at timestamptz not null,
  scope text,
  subject text not null,
  operation text not null,
  input jsonb not null
);
create index if not exists levee_audit_scope_at on public.levee_audit (scope, at);
drop trigger if exists levee_audit_append_only on public.levee_audit;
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
create table if not exists public.levee_scope_parent (
  partition text primary key,
  parent text not null check (parent <> '')
);
create table if not exists public.levee_scope_parents_source (
  only_one boolean primary key default true check (only_one),
  relation regclass not null,
  partition_column name not null,
  parent_column name not null
);
create table if not exists public.levee_partition_claim (
  parent text not null,
  kind text not null check (kind in ('dedup', 'route')),
  key text not null check (key <> ''),
  partition text not null,
  at timestamptz not null default now(),
  primary key (parent, kind, key)
);
create index if not exists levee_partition_claim_partition on public.levee_partition_claim (partition) where kind = 'route';
revoke all on table public.levee_scope_parent from public;
revoke all on table public.levee_scope_parents_source from public;
revoke all on table public.levee_partition_claim from public;
-- The scope's own partition's parent, looked up: what a pin holds, and what an unpinned transaction reads each time.
create or replace function public.levee_scope_parent_lookup() returns text language sql stable security definer
  set search_path = public, pg_temp
  as $$ select p.parent from public.levee_scope_parent p
        where public.levee_scope() <> '' and p.partition = split_part(public.levee_scope(), ':', 1) $$;
-- Null for the platform, which every parent's rows are open to anyway, and for a scope with no parent.
create or replace function public.levee_parent() returns text language sql stable security definer
  set search_path = public, pg_temp
  as $$ select case
    when public.levee_platform() then null
    when starts_with(coalesce(current_setting('levee.parent', true), ''), '=')
      then nullif(substr(current_setting('levee.parent', true), 2), '')
    else public.levee_scope_parent_lookup() end $$;
-- What the unit of work sets levee.parent to, after levee.scope: no argument, so the runtime role learns only its own
-- scope's parent.
create or replace function public.levee_scope_parent_pin() returns text language sql stable security definer
  set search_path = public, pg_temp
  as $$ select '=' || case when public.levee_platform() then '' else coalesce(public.levee_scope_parent_lookup(), '') end $$;
-- What the unit of work pins a partition's transaction with for a caller held to p_parent (an organization's webhook),
-- in place of levee_scope_parent_pin: the partition's row, held for share in a write so a move waits for its commit,
-- is p_parent's, or nothing is pinned and it answers false. Read-only, Postgres takes no lock: the unit of work runs
-- such a read at repeatable read, so every statement after sees the snapshot this one checked.
create or replace function public.levee_scope_parent_hold(p_parent text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text;
  begin
    if public.levee_platform() or public.levee_scope() = '' or coalesce(p_parent, '') = '' then
      return false;
    end if;
    if current_setting('transaction_read_only') = 'on' then
      select p.parent into v_parent from public.levee_scope_parent p
        where p.partition = split_part(public.levee_scope(), ':', 1);
    else
      select p.parent into v_parent from public.levee_scope_parent p
        where p.partition = split_part(public.levee_scope(), ':', 1) for share;
    end if;
    if v_parent is distinct from p_parent then
      return false;
    end if;
    perform set_config('levee.parent', '=' || v_parent, true);
    perform set_config('levee.parent_held', v_parent, true);
    return true;
  end $$;
-- A read at p_parent's level: no partition (levee.scope is ''), read-only, its parent pinned. False, pinning nothing,
-- for any other transaction.
create or replace function public.levee_scope_parent_pin_level(p_parent text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() <> '' or coalesce(p_parent, '') = ''
      or current_setting('transaction_read_only') <> 'on' then
      return false;
    end if;
    perform set_config('levee.parent', '=' || p_parent, true);
    return true;
  end $$;
-- Whether the transaction reads at a parent's level: no partition, its parent pinned. It reads the transaction's own
-- settings and nothing else, as levee_scope() does, so every role a policy that calls it holds may.
create or replace function public.levee_parent_level() returns boolean language sql stable security invoker
  set search_path = public, pg_temp
  as $$ select not public.levee_platform() and public.levee_scope() = ''
    and starts_with(coalesce(current_setting('levee.parent', true), ''), '=')
    and length(current_setting('levee.parent', true)) > 1 $$;
-- A claim of p_key under the transaction's held parent, for its partition: made, or the partition holding it. Its
-- partition's row is held for share again and must still be the held parent's (a transient refusal, retried,
-- otherwise), so a move waits for this transaction and its claims commit or roll back with its write.
create or replace function public.levee_partition_claim(p_kind text, p_key text) returns table (acquired boolean, holder text)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := split_part(public.levee_scope(), ':', 1);
  declare v_held text := coalesce(current_setting('levee.parent_held', true), '');
  declare v_parent text;
  declare v_holder text;
  begin
    if public.levee_platform() or public.levee_scope() = '' or v_held = ''
      or coalesce(current_setting('levee.parent', true), '') <> '=' || v_held then
      raise exception 'A claim is made in a partition''s write by a caller held to its parent' using errcode = '42501';
    end if;
    if p_kind is null or p_kind not in ('dedup', 'route') or coalesce(p_key, '') = '' then
      raise exception 'A claim is a dedup or a route, of a key that isn''t empty' using errcode = '22023';
    end if;
    select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition for share;
    if v_parent is distinct from v_held then
      raise exception 'The partition moved from its parent since its transaction was pinned' using errcode = '40001';
    end if;
    insert into public.levee_partition_claim as c (parent, kind, key, partition) values (v_held, p_kind, p_key, v_partition)
      on conflict do nothing returning c.partition into v_holder;
    if v_holder is not null then
      return query select true, v_holder;
      return;
    end if;
    select c.partition into v_holder from public.levee_partition_claim c where c.parent = v_held and c.kind = p_kind and c.key = p_key;
    return query select false, v_holder;
  end $$;
-- The partition holding p_key's route under the parent a parent-level read is pinned to; null for any other transaction.
create or replace function public.levee_partition_route(p_key text) returns text language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.partition from public.levee_partition_claim c
        where public.levee_parent_level() and c.parent = public.levee_parent() and c.kind = 'route' and c.key = p_key $$;
-- Whether a parent is declared at all: the unit of work pins only then, so an app with none spends no round trip on it.
create or replace function public.levee_scope_parents_declared() returns boolean language sql stable security definer
  set search_path = public, pg_temp
  as $$ select exists (select 1 from public.levee_scope_parents_source) $$;
-- What lets a partition write the table naming its parent: a permissive policy that admits a write to anyone but the
-- platform (a policy is held by what it says, not its name), or no forced row-level security at all.
create or replace function public.levee_scope_parents_unheld(p_source regclass) returns setof text language sql stable security definer
  set search_path = public, pg_temp
  as $$
    select p_source::text || ': not held by forced row-level security, so a partition could write its own parent'
    from pg_catalog.pg_class c
    where c.oid = p_source and not (c.relrowsecurity and c.relforcerowsecurity
      and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source))
    union all
    select p_source::text || ': its policy ' || p.polname || ' admits a write to more than the platform, so a partition could write its own parent'
    from pg_catalog.pg_policy p
    where p.polrelid = p_source and p.polpermissive and p.polcmd <> 'r'
      and (coalesce(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), pg_catalog.pg_get_expr(p.polqual, p.polrelid), '')
             not in ('public.levee_platform()', 'levee_platform()')
        or coalesce(pg_catalog.pg_get_expr(p.polqual, p.polrelid), 'public.levee_platform()')
             not in ('public.levee_platform()', 'levee_platform()'))
  $$;
-- Each parent's table whose column isn't the parent column's type: the two could spell one parent differently ('01'
-- and 1), whichever was declared first.
create or replace function public.levee_scope_parents_mistyped(p_source regclass, p_parent_column name) returns setof text language sql stable security definer
  set search_path = public, pg_temp
  as $$
    select distinct p.polrelid::regclass::text || '.' || a.attname || ' is ' || pg_catalog.format_type(a.atttypid, a.atttypmod)
      || ', not ' || pg_catalog.format_type(s.atttypid, s.atttypmod) || ' as ' || p_source::text || '.' || p_parent_column
      || ' is, so the two could name one parent differently'
    from pg_catalog.pg_policy p
    join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
      and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0
    join pg_catalog.pg_attribute a on a.attrelid = d.refobjid and a.attnum = d.refobjsubid
    join pg_catalog.pg_attribute s on s.attrelid = p_source and s.attname = p_parent_column
    where p.polname = 'levee_parent_read' and (a.atttypid, a.atttypmod) is distinct from (s.atttypid, s.atttypmod)
  $$;
-- What holds the mapping, wrong: read by the Host's start, as the runtime role, which reads none of it.
create or replace function public.levee_scope_parents_problems() returns setof text language sql stable security definer
  set search_path = public, pg_temp
  as $$
    -- A trigger fires in an ordinary session only enabled as origin or always: a replica's, or a disabled one, doesn't.
    select s.relation::text || ': its trigger ' || t.name || ' is missing, disabled, fires on a replica alone, or runs another function'
    from public.levee_scope_parents_source s
    cross join (values ('levee_scope_parent_insert'), ('levee_scope_parent_update'), ('levee_scope_parent_delete'),
      ('levee_scope_parent_truncate')) t(name)
    where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = s.relation and g.tgname = t.name
      and g.tgenabled in ('O', 'A') and g.tgfoid = to_regprocedure('public.levee_scope_parent_sync()'))
    union all
    select u from public.levee_scope_parents_source s cross join lateral public.levee_scope_parents_unheld(s.relation) u
    union all
    select m from public.levee_scope_parents_source s cross join lateral public.levee_scope_parents_mistyped(s.relation, s.parent_column) m
  $$;
-- The app's table, statement by statement: each partition the statement touched is mapped again from the table as it
-- now is, never from the statement's own rows, which a nested write (an app's trigger moving the row it inserted)
-- may have changed since. Read as the platform, past the table's own policy, for this function alone. Every kept
-- read moves on (a write of no tenant's), since what any partition's parent is may have changed.
create or replace function public.levee_scope_parent_sync() returns trigger language plpgsql security definer
  set search_path = public, pg_temp
  as $$
  declare s record;
  declare v_touched text[];
  declare v_partitions text[];
  declare v_parents text[];
  declare v_empty text;
  declare v_was text := current_setting('levee.platform', true);
  begin
    select * into s from public.levee_scope_parents_source;
    if s is null or s.relation <> tg_relid then
      return null;
    end if;
    if tg_op = 'TRUNCATE' then
      delete from public.levee_scope_parent;
      delete from public.levee_partition_claim c where c.kind = 'route';
    else
      if tg_op = 'INSERT' then
        execute format('select array_agg(%1$I::text) from new_rows', s.partition_column) into v_touched;
      elsif tg_op = 'UPDATE' then
        execute format('select array_agg(p) from (select %1$I::text p from old_rows union select %1$I::text from new_rows) t', s.partition_column)
          into v_touched;
      else
        execute format('select array_agg(%1$I::text) from old_rows', s.partition_column) into v_touched;
      end if;
      perform set_config('levee.platform', 'on', true);
      execute format('select string_agg(%1$I::text, '', '') from %3$s where %1$I::text = any ($1) and nullif(%2$I::text, '''') is null',
        s.partition_column, s.parent_column, s.relation) into v_empty using v_touched;
      if v_empty is not null then
        raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
      end if;
      -- Taken for update, in one order: a write a caller held to a parent sends holds its partition's row for share from
      -- its pin to its commit, so a move waits for it, never lands between its pin and its claims.
      perform 1 from public.levee_scope_parent m where m.partition = any (v_touched) order by m.partition for update;
      execute format('select coalesce(array_agg(%1$I::text), ''{}''), coalesce(array_agg(%2$I::text), ''{}'') from %3$s where %1$I::text = any ($1)',
        s.partition_column, s.parent_column, s.relation) into v_partitions, v_parents using v_touched;
      delete from public.levee_scope_parent m where m.partition = any (v_touched) and not (m.partition = any (v_partitions));
      insert into public.levee_scope_parent (partition, parent) select * from unnest(v_partitions, v_parents)
        on conflict (partition) do update set parent = excluded.parent where public.levee_scope_parent.parent is distinct from excluded.parent;
      -- A route is its partition's under its parent: a partition moved or gone takes its routes with it. An event's
      -- claim is the parent's, and stays.
      delete from public.levee_partition_claim c where c.kind = 'route' and c.partition = any (v_touched)
        and not exists (select 1 from public.levee_scope_parent m where m.partition = c.partition and m.parent = c.parent);
      perform set_config('levee.platform', coalesce(v_was, ''), true);
    end if;
    if to_regprocedure('public.levee_read_generation_count(text)') is not null then
      perform public.levee_read_generation_count('');
    end if;
    return null;
  end $$;
revoke all on function public.levee_scope_parent_lookup() from public;
revoke all on function public.levee_parent() from public;
revoke all on function public.levee_scope_parent_pin() from public;
revoke all on function public.levee_scope_parents_declared() from public;
revoke all on function public.levee_scope_parents_problems() from public;
revoke all on function public.levee_scope_parents_unheld(regclass) from public;
revoke all on function public.levee_scope_parents_mistyped(regclass, name) from public;
revoke all on function public.levee_scope_parent_sync() from public;
revoke all on function public.levee_scope_parent_hold(text) from public;
revoke all on function public.levee_scope_parent_pin_level(text) from public;
revoke all on function public.levee_partition_claim(text, text) from public;
revoke all on function public.levee_partition_route(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_parent(), public.levee_scope_parent_pin(), '
      || 'public.levee_scope_parents_declared(), public.levee_scope_parents_problems(), '
      || 'public.levee_scope_parent_hold(text), public.levee_scope_parent_pin_level(text), '
      || 'public.levee_partition_claim(text, text), public.levee_partition_route(text) to %I', public.levee_runtime());
  end if;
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
-- The parent the claim's transaction read its parent's rows as (0.0.1-alpha.6.3): an answer kept under one isn't
-- replayed to a retry that reads as another, since the partition has moved between them.
alter table public.levee_idempotency add column if not exists parent text;
alter table public.levee_idempotency enable row level security;
alter table public.levee_idempotency force row level security;
drop policy if exists levee_idempotency_scope on public.levee_idempotency;
create policy levee_idempotency_scope on public.levee_idempotency
  using (public.levee_platform() or scope = public.levee_scope())
  with check (scope = public.levee_scope());
-- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
-- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
-- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
-- result that may not be replayed (its contract declares a secret, or it was kept under another parent) isn't read, whatever was kept.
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
      insert into public.levee_idempotency (scope, subject, operation, key, input_hash, expires_at, parent)
        values (v_scope, p_subject, p_operation, p_key, p_hash, 'infinity', public.levee_parent())
        on conflict do nothing;
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
      -- One read of the row: its result only when it may be replayed.
      select i.input_hash, case when p_replayable and i.parent is not distinct from public.levee_parent() then i.result end as result
        into r from public.levee_idempotency i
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
  -- Looked up only where its role may: once LeveeSchema.Roles has taken PUBLIC's usage of public away, a schema's
  -- owner that holds none of its own is refused by a name looked up there, not told it isn't there.
  if exists (select 1 from pg_catalog.pg_namespace where nspname = 'public') and pg_catalog.has_schema_privilege('public', 'usage') then
    if to_regclass('public.oxbow_job') is not null and to_regclass('public.levee_process_job_table') is not null then
      insert into public.levee_process_job_table (job_table) values ('public.oxbow_job'::regclass) on conflict do nothing;
    end if;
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
-- The page and element a web says a write came from (0.0.1-alpha.6): null in every record from before, and in one
-- no web sent. A column's definition alone, so no record is rewritten.
alter table public.levee_audit add column if not exists ui jsonb;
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
    insert into public.levee_audit (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
        ui)
      values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
        p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui');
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
create table if not exists public.levee_read_generation (
  partition text not null,
  writes bigint not null
);
create index if not exists levee_read_generation_partition on public.levee_read_generation (partition);
-- A write in p_scope's partition, counted in this transaction: what's before the scope's first ':' (a tenant, whose
-- modes share it), as LeveeSchema.PartitionIsolation reads it; '' for a write in no tenant's scope, which every
-- read's key holds too. Every sixteenth transaction folds the rows no other holds, by its id, so how often is
-- the same on every run.
create or replace function public.levee_read_generation_count(p_scope text) returns void language plpgsql
  set search_path = public, pg_temp
  as $$
  declare v_partition text := coalesce(split_part(p_scope, ':', 1), '');
  begin
    insert into public.levee_read_generation (partition, writes) values (v_partition, 1);
    if pg_current_xact_id()::text::bigint % 16 = 0 then
      with folded as (
        delete from public.levee_read_generation g where g.ctid = any (array(
          select f.ctid from public.levee_read_generation f where f.partition = v_partition for update skip locked))
        returning g.writes)
      insert into public.levee_read_generation (partition, writes) select v_partition, sum(writes) from folded having count(*) > 0;
    end if;
  end $$;
create or replace function public.levee_read_generation_bump() returns trigger language plpgsql security definer
  set search_path = public, pg_temp
  as $$ begin perform public.levee_read_generation_count(new.scope); return null; end $$;
drop trigger if exists levee_audit_read_generation on public.levee_audit;
create trigger levee_audit_read_generation after insert on public.levee_audit
  for each row execute function public.levee_read_generation_bump();
-- The transaction's own partition's generation and the shared one, as '<partition>:<shared>', and the parent it reads
-- its parent's rows as, after a '|': a partition moved to another parent reads other rows under the same counts.
-- Null for a platform operation's, which nothing keeps.
create or replace function public.levee_read_generations() returns text language sql stable security definer
  set search_path = public, pg_temp
  as $$
    select case when public.levee_platform() then null else
      coalesce((select sum(g.writes) from public.levee_read_generation g
        where public.levee_scope() <> '' and g.partition = split_part(public.levee_scope(), ':', 1)), 0)::text
      || ':' || coalesce((select sum(g.writes) from public.levee_read_generation g where g.partition = ''), 0)::text
      || '|' || coalesce(public.levee_parent(), '') end
  $$;
revoke all on table public.levee_read_generation from public;
revoke all on function public.levee_read_generation_bump() from public;
revoke all on function public.levee_read_generation_count(text) from public;
revoke all on function public.levee_read_generations() from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_read_generations() to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_billed_send (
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
alter table public.levee_billed_send add column if not exists connection text;
-- The send it's sent again after, its credential refused: null for every send from before, and any other.
alter table public.levee_billed_send add column if not exists retry_of uuid;
create index if not exists levee_billed_send_scope_at on public.levee_billed_send (scope, at);
create index if not exists levee_billed_send_at on public.levee_billed_send (at, id);
alter table public.levee_billed_send enable row level security;
alter table public.levee_billed_send force row level security;
-- The scope a send is recorded in: the transaction's own, null for a platform operation's.
create or replace function public.levee_billed_send_scope() returns text language sql stable
  as $$ select case when public.levee_platform() then null else public.levee_scope() end $$;
-- A tenant's sends are its scope's; an unscoped operation's are kept under '' (its scope), apart from a platform
-- operation's, kept under null, which only the platform reads or writes. A read at a parent's level has no scope
-- either, and isn't an unscoped operation: it reads none.
drop policy if exists levee_scope on public.levee_billed_send;
drop policy if exists levee_billed_send_read on public.levee_billed_send;
create policy levee_billed_send_read on public.levee_billed_send for select
  using (public.levee_platform() or (scope = public.levee_scope() and not public.levee_parent_level()));
drop policy if exists levee_billed_send_insert on public.levee_billed_send;
create policy levee_billed_send_insert on public.levee_billed_send for insert
  with check (scope is not distinct from public.levee_billed_send_scope());
drop policy if exists levee_billed_send_update on public.levee_billed_send;
create policy levee_billed_send_update on public.levee_billed_send for update
  using (scope is not distinct from public.levee_billed_send_scope())
  with check (scope is not distinct from public.levee_billed_send_scope());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_billed_send'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_billed_send'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_billed_send'::regclass);
end $levee$;
-- Each writer holds itself to the transaction's scope, whoever owns it: an owner above row-level security (a
-- superuser, one that bypasses it) would otherwise write and close any scope's send.
drop function if exists public.levee_billed_send_begin(uuid, text, text, text, text, text);
drop function if exists public.levee_billed_send_begin(uuid, text, text, text, text, text, text);
drop function if exists public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid);
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid)
  returns uuid language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_id uuid;
  begin
    if p_scope is distinct from v_scope then
      raise exception 'A billed send is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- The id of the row the insert made, none when something skipped it (a trigger of anyone's): the send isn't made then.
    insert into public.levee_billed_send (id, at, scope, subject, operation, provider, action, connection, retry_of)
      values (p_id, now(), v_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of)
      returning id into v_id;
    -- A record a handler reads (IBilledSends), committed apart from any audit: a kept read of it is dropped as it commits.
    perform public.levee_read_generation_count(v_scope);
    return v_id;
  end $$;
-- Once: an outcome recorded is never changed, and a send of another scope's is never reached. Answers whether it closed one.
drop function if exists public.levee_billed_send_end(uuid, text, integer, text, boolean, integer);
create function public.levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean,
  p_attempts integer)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    update public.levee_billed_send
      set outcome = p_outcome, status = p_status, failure = p_failure, may_have_reached = p_may_have_reached, attempts = p_attempts,
        ended_at = clock_timestamp()
      where id = p_id and outcome is null and scope is not distinct from public.levee_billed_send_scope();
    if found then
      perform public.levee_read_generation_count(public.levee_billed_send_scope());
    end if;
    return found;
  end $$;
-- alpha.6's and alpha.6.1's writers, kept as ones that name no connection or no send retried: an instance of either
-- still running as the owner upgrades (a rolling deploy) records its sends, and one that restarts finds the writer
-- its start check asks for.
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, null) $$;
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, null, null) $$;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text) from public;
revoke all on function public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
      || 'public.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
      || 'public.levee_billed_send_begin(uuid, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_job_end (
  job_table regclass not null,
  job_id bigint not null,
  state text not null check (state in ('succeeded', 'pending_discard', 'discarded', 'discard_refused')),
  scope text not null,
  platform boolean not null,
  subject text not null,
  system boolean not null,
  caller_scope text,
  credential text,
  ended text,
  error_code text,
  error_kind text,
  attempts integer,
  may_have_reached boolean,
  discard text,
  discard_input text,
  sealed boolean not null default false,
  refused text,
  at timestamptz not null default clock_timestamp(),
  settled_at timestamptz,
  primary key (job_table, job_id)
);
-- No policy and no grant: the runtime role reaches it through the functions below alone; their owner reads it whole.
alter table public.levee_job_end enable row level security;
revoke all on table public.levee_job_end from public;
alter table public.levee_billed_send add column if not exists job_table regclass;
alter table public.levee_billed_send add column if not exists job_id bigint;
create index if not exists levee_billed_send_job on public.levee_billed_send (job_table, job_id) where job_id is not null;

-- A job table the owner named (as the process keys' sweep reads), in public, where Levee holds Oxbow's, and the
-- attempt guard Oxbow's install has for it: its name is the table's, its prefix before 'job'. Refused where
-- row-level security would hide a job from the owner, which would read as gone.
create or replace function public.levee_job_end_hold_of(p_jobs regclass) returns text
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_schema text;
  declare v_name text;
  begin
    select n.nspname, c.relname into v_schema, v_name from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = p_jobs;
    if v_schema is distinct from 'public' or right(v_name, 3) <> 'job'
       or not exists (select 1 from public.levee_process_job_table t where t.job_table = p_jobs) then
      raise exception '% isn''t a job table the schema''s owner named', p_jobs
        using hint = 'Run LeveeSchema.ProcessJobTable(''' || p_jobs::text || ''') as the owner, after Oxbow''s tables.';
    end if;
    if pg_catalog.row_security_active(p_jobs) then
      raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', p_jobs, current_user
        using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
    end if;
    return 'levee_' || left(v_name, -3) || 'hold_attempt';
  end $$;
-- The attempt's lock, in this transaction: Oxbow's guard, which holds it to the job's own caller where it may act and
-- raises LVJ01 for an attempt no longer running.
create or replace function public.levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$ begin execute format('select public.%I($1, $2)', public.levee_job_end_hold_of(p_jobs)) using p_job, p_attempted; end $$;
-- Who the transaction runs as, against an end's own.
create or replace function public.levee_job_end_caller(e public.levee_job_end) returns boolean
  language sql stable set search_path = public, pg_temp
  as $$ select e.subject = current_setting('levee.subject', true) and e.system = (coalesce(current_setting('levee.system', true), '') = 'on')
           and e.scope = public.levee_scope() and e.platform = public.levee_platform() $$;
-- The transaction as Levee marked it: 'levee' for its bookkeeping, or p_mark for one job's discard's unit. A
-- platform operation's SQL is no part of either, whatever its scope.
create or replace function public.levee_job_end_guard(p_mark text) returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.job_end', true), '') <> p_mark then
      raise exception 'A job''s end is written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- The job's operation committing: its success, under its attempt's lock. An end decided already is the job's, so
-- this attempt's commit fails as a superseded one's does.
create or replace function public.levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_state text;
  begin
    perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
    insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, settled_at)
      values (p_jobs, p_job, 'succeeded', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', clock_timestamp())
      on conflict do nothing;
    if not found then
      select e.state into v_state from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job;
      if v_state <> 'succeeded' then
        raise exception 'Job %''s end was decided already (%)', p_job, v_state using errcode = 'LVJ01';
      end if;
    end if;
  end $$;
-- Who may decide a job's end: its attempt, under its lock; or, for an end Oxbow decided, the job's own caller once the
-- job is final.
create or replace function public.levee_job_end_held(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_final boolean;
  begin
    if p_attempted is not null then
      perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
      return;
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select state::text in (''cancelled'', ''discarded'') and public.levee_oxbow_runs_as(kind, '
      || 'public.levee_oxbow_caller(kind, args, metadata), false) from %s where id = $1', p_jobs) into v_final using p_job;
    if not coalesce(v_final, false) then
      raise exception 'Job % isn''t one of this caller''s Oxbow ended: its end is its run''s', p_job using errcode = 'LVJ01';
    end if;
  end $$;
-- Whether a billed send of the job's may have reached its vendor: one with no outcome, or handed to the wire, its
-- credential not refused.
create or replace function public.levee_job_end_reached_of(p_jobs regclass, p_job bigint) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select coalesce(bool_or(b.outcome is null or (b.may_have_reached and b.failure is distinct from 'provider.credential_refused')), false)
        from public.levee_billed_send b where b.job_table = p_jobs and b.job_id = p_job $$;
create or replace function public.levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns boolean
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_held(p_jobs, p_job, p_attempted);
    return public.levee_job_end_reached_of(p_jobs, p_job);
  end $$;
-- The end, decided once, as its decider holds it, with what its discard was made of: whether a send may have reached
-- its vendor is read again here, in the same transaction, and must be what the discard was made with. A success
-- committed first stands.
create or replace function public.levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_ended text, p_code text,
  p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text)
  returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_reached boolean;
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_held(p_jobs, p_job, p_attempted);
    v_reached := public.levee_job_end_reached_of(p_jobs, p_job);
    if v_reached is distinct from p_reached then
      raise exception 'Job %''s sends changed while its end was decided', p_job using errcode = '40001';
    end if;
    insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended, error_code,
      error_kind, attempts, may_have_reached, discard, discard_input, sealed)
      values (p_jobs, p_job, 'pending_discard', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', p_caller_scope, p_credential, p_ended, p_code, p_kind, p_attempts, v_reached,
        p_discard, p_input, p_sealed)
      on conflict do nothing;
    return (select to_jsonb(e) from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job);
  end $$;
-- An end, read and never changed.
create or replace function public.levee_job_end_find(p_jobs regclass, p_job bigint) returns jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard('levee');
    return (select to_jsonb(e) from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job);
  end $$;
-- A discard's unit, before its handler: the pending end, locked until it commits, as its own caller in its scope.
-- False once it's delivered or refused, so a second delivery stops.
create or replace function public.levee_job_end_take(p_jobs regclass, p_job bigint) returns boolean
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard(p_job || '@' || p_jobs::oid);
    perform 1 from public.levee_job_end e
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and public.levee_job_end_caller(e) for update;
    return found;
  end $$;
create or replace function public.levee_job_end_delivered(p_jobs regclass, p_job bigint) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard(p_job || '@' || p_jobs::oid);
    update public.levee_job_end e set state = 'discarded', settled_at = clock_timestamp()
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and public.levee_job_end_caller(e);
    if not found then
      raise exception 'Job %''s discard isn''t pending for this caller', p_job using errcode = 'LVJ01';
    end if;
  end $$;
-- Levee's own, as the platform: the discard refused for good, or the end refused before any was decided (its caller
-- not restored as who enqueued it), by a run whose attempt (p_attempted) is still the one running, under its lock,
-- so a superseded run's refusal loses to its rescuer's end.
create or replace function public.levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_refused text, p_scope text,
  p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text,
  p_attempts integer) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_held boolean;
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s discard is refused by Levee alone' using errcode = '42501';
    end if;
    if p_attempted is not null then
      perform public.levee_job_end_hold_of(p_jobs);
      execute format('select true from %s where id = $1 and state = ''running'' and attempted_at = $2 for share', p_jobs)
        into v_held using p_job, p_attempted;
      if v_held is null then
        raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
      end if;
    end if;
    update public.levee_job_end e set state = 'discard_refused', refused = p_refused, settled_at = clock_timestamp()
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard';
    if not found then
      insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended,
        error_code, error_kind, attempts, refused, settled_at)
        values (p_jobs, p_job, 'discard_refused', p_scope, p_platform, p_subject, p_system, p_caller_scope, p_credential, p_ended, p_code,
          p_kind, p_attempts, p_refused, clock_timestamp())
        on conflict do nothing;
    end if;
  end $$;
-- Pending ends no run of their job will deliver: its row gone, or final.
create or replace function public.levee_job_end_stranded(p_jobs regclass) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s stranded ends are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select to_jsonb(e) from public.levee_job_end e where e.job_table = $1 and e.state = ''pending_discard'' '
      || 'and not exists (select 1 from %s j where j.id = e.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by e.at, e.job_id', p_jobs) using p_jobs;
  end $$;
-- A settled end, kept while its job's row is: Oxbow may run a job again in any state it keeps. A pending one stays
-- until it's delivered or refused.
create or replace function public.levee_job_end_sweep(p_jobs regclass) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s ends are swept by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('delete from public.levee_job_end e where e.job_table = $1 and e.state <> ''pending_discard'' '
      || 'and not exists (select 1 from %s j where j.id = e.job_id)', p_jobs) using p_jobs;
  end $$;
-- A billed send made in a job's run, naming the job; alpha.6.5's writer beside it, for an instance that names none.
create or replace function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint)
  returns uuid language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_id uuid := public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of);
  begin
    update public.levee_billed_send set job_table = p_job_table, job_id = p_job where id = v_id;
    return v_id;
  end $$;
revoke all on function public.levee_job_end_hold_of(regclass) from public;
revoke all on function public.levee_job_end_hold(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_caller(public.levee_job_end) from public;
revoke all on function public.levee_job_end_guard(text) from public;
revoke all on function public.levee_job_end_succeed(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_held(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_reached_of(regclass, bigint) from public;
revoke all on function public.levee_job_end_reached(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text) from public;
revoke all on function public.levee_job_end_find(regclass, bigint) from public;
revoke all on function public.levee_job_end_take(regclass, bigint) from public;
revoke all on function public.levee_job_end_delivered(regclass, bigint) from public;
revoke all on function public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer) from public;
revoke all on function public.levee_job_end_stranded(regclass) from public;
revoke all on function public.levee_job_end_sweep(regclass) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_job_end_hold(regclass, bigint, timestamptz), public.levee_job_end_succeed(regclass, bigint, timestamptz), public.levee_job_end_reached(regclass, bigint, timestamptz), public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text), public.levee_job_end_find(regclass, bigint), public.levee_job_end_take(regclass, bigint), public.levee_job_end_delivered(regclass, bigint), public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer), public.levee_job_end_stranded(regclass), public.levee_job_end_sweep(regclass), public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_inbound (
  id uuid primary key,
  source text not null,
  namespace text not null,
  key_kind text not null check (key_kind in ('vendor', 'body_hash')),
  event_key text not null,
  connection text not null,
  subject text not null,
  bound_scope text,
  bound_parent text,
  payload text,
  state text not null default 'pending' check (state in ('pending', 'processed', 'failed', 'refused', 'rejected')),
  code text,
  reason text,
  job_table regclass,
  job_id bigint,
  attempts integer not null default 0,
  max_attempts integer not null check (max_attempts > 0),
  last_attempted_at timestamptz,
  received_at timestamptz not null default clock_timestamp(),
  last_received_at timestamptz not null default clock_timestamp(),
  settled_at timestamptz,
  unique (source, namespace, key_kind, event_key),
  constraint levee_inbound_binding check (bound_scope is null or bound_parent is null)
);
-- Before 0.0.1-alpha.6.9 a delivery was bound to a scope or a parent, never neither: that check, found by its exact
-- definition whatever it's named (the new one's name included), gives way to one that admits the platform's.
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK (((bound_scope IS NULL) <> (bound_parent IS NULL)))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_binding') then
    alter table public.levee_inbound add constraint levee_inbound_binding check (bound_scope is null or bound_parent is null);
  end if;
end $levee$;
create index if not exists levee_inbound_job on public.levee_inbound (job_table, job_id) where job_id is not null;
create index if not exists levee_inbound_pending on public.levee_inbound (source) where state = 'pending';
create table if not exists public.levee_inbound_decision (
  receipt uuid not null references public.levee_inbound (id) on delete cascade,
  step text not null,
  result text not null,
  at timestamptz not null default clock_timestamp(),
  primary key (receipt, step)
);
-- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
alter table public.levee_inbound enable row level security;
alter table public.levee_inbound_decision enable row level security;
revoke all on table public.levee_inbound from public;
revoke all on table public.levee_inbound_decision from public;

-- The transaction as Levee marked it: its own bookkeeping of deliveries. A platform operation's SQL is no part of it.
create or replace function public.levee_inbound_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.inbound', true), '') <> 'levee' then
      raise exception 'A vendor''s deliveries are written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A processing job for p_receipt, inserted as the owner: the one way a job of this kind is made.
create or replace function public.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer)
  returns bigint language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_job bigint;
  begin
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, $4) returning id', p_jobs)
      into v_job using 'levee_inbound', jsonb_build_object('receipt', p_receipt), p_queue, least(p_max_attempts + 3, 32767)::smallint;
    update public.levee_inbound set job_table = p_jobs, job_id = v_job where id = p_receipt;
    return v_job;
  end $$;
-- A verified delivery, kept with its processing job in this transaction; a duplicate (the same key in the same
-- namespace) keeps nothing new but when it was last received, and is answered as the delivery it repeats.
create or replace function public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_payload text, p_queue text, p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  begin
    perform public.levee_inbound_guard();
    insert into public.levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent, payload,
      max_attempts)
      values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_payload, p_max_attempts)
      on conflict (source, namespace, key_kind, event_key) do update set last_received_at = clock_timestamp()
      returning id, xmax = 0 as inserted into r;
    if r.inserted then
      perform public.levee_inbound_enqueue(p_jobs, r.id, p_queue, p_max_attempts);
    end if;
    return jsonb_build_object('id', r.id, 'duplicate', not r.inserted);
  end $$;
-- The job p_job's attempt p_attempted, held for share in this transaction, as the delivery's current job; raises
-- LVJ01 when it isn't the one running.
create or replace function public.levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_held boolean;
  begin
    if p_receipt.job_table is distinct from p_jobs or p_receipt.job_id is distinct from p_job then
      raise exception 'Job % isn''t delivery %''s job', p_job, p_receipt.id using errcode = 'LVJ01';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s where id = $1 and kind = $2 and state = ''running'' and attempted_at = $3 for share', p_jobs)
      into v_held using p_job, 'levee_inbound', p_attempted;
    if v_held is null then
      raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
    end if;
  end $$;
-- A write the delivery's processing sends, held in its own transaction to the job's attempt and to the binding the
-- delivery was accepted under: its subject, and its scope, a partition of its parent, or, bound to the platform, no
-- tenant's scope and no parent's level, as the system.
create or replace function public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    select * into r from public.levee_inbound i where i.id = p_receipt;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.subject is distinct from current_setting('levee.subject', true)
       or (r.bound_scope is not null and r.bound_scope is distinct from public.levee_scope())
       or (r.bound_parent is not null and r.bound_parent is distinct from public.levee_parent())
       or (r.bound_scope is null and r.bound_parent is null
           and (public.levee_scope() <> '' or public.levee_parent() is not null
                or current_setting('levee.system', true) is distinct from 'on')) then
      raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
    end if;
  end $$;
-- The delivery its job's attempt processes, as the attempt begins: counted once per attempt, whatever loads it.
create or replace function public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found then
      return null;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.state = 'pending' and r.last_attempted_at is distinct from p_attempted then
      update public.levee_inbound i set attempts = i.attempts + 1, last_attempted_at = p_attempted where i.id = r.id
        returning * into r;
    end if;
    return to_jsonb(r);
  end $$;
-- What a step read and decided on, recorded once: the first recorded is every rerun's.
create or replace function public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    insert into public.levee_inbound_decision (receipt, step, result)
      select p_receipt, p_step, p_result where exists (select 1 from public.levee_inbound i where i.id = p_receipt and i.state = 'pending')
      on conflict do nothing;
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
create or replace function public.levee_inbound_decision(p_receipt uuid, p_step text)
  returns text language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
-- How the delivery ended, by the attempt still running, under its lock: processed drops its payload and what it
-- decided; any other end keeps them until the replay window passes.
create or replace function public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_state text, p_code text,
  p_reason text) returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if p_state not in ('processed', 'failed', 'refused', 'rejected') then
      raise exception 'A delivery doesn''t end %', p_state;
    end if;
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found or r.state <> 'pending' then
      raise exception 'Job %''s delivery isn''t pending', p_job using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    update public.levee_inbound i set state = p_state, code = p_code, reason = p_reason, settled_at = clock_timestamp(),
        payload = case when p_state = 'processed' then null else i.payload end
      where i.id = r.id;
    if p_state = 'processed' then
      delete from public.levee_inbound_decision d where d.receipt = r.id;
    end if;
  end $$;
-- Pending deliveries no run of their job will process: its row gone, or final. Levee's own, as the platform.
drop function if exists public.levee_inbound_stranded(regclass);
create or replace function public.levee_inbound_stranded(p_jobs regclass, p_source text) returns setof uuid
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s stranded deliveries are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select i.id from public.levee_inbound i where i.state = ''pending'' and i.job_table = $1 and i.source = $2 '
      || 'and not exists (select 1 from %s j where j.id = i.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by i.received_at, i.id', p_jobs) using p_jobs, p_source;
  end $$;
-- A stranded delivery given a job again while it has attempts left, its count carried; failed once they're spent.
create or replace function public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_live boolean;
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are requeued by Levee alone' using errcode = '42501';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt and i.state = 'pending' for update;
    if not found then
      return 'settled';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s j where j.id = $1 and j.state::text not in (''completed'', ''cancelled'', ''discarded'')', p_jobs)
      into v_live using r.job_id;
    if r.job_table = p_jobs and v_live then
      return 'live';
    end if;
    if r.attempts >= r.max_attempts then
      update public.levee_inbound i set state = 'failed', code = 'inbound.attempts_spent', settled_at = clock_timestamp() where i.id = r.id;
      return 'failed';
    end if;
    perform public.levee_inbound_enqueue(p_jobs, r.id, p_queue, r.max_attempts - r.attempts);
    return 'requeued';
  end $$;
-- A source's settled deliveries swept: a failed one's payload and decisions once its replay window passes, every
-- settled one's row once its retention passes, and the keys its writes were kept under once nothing replays them.
create or replace function public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are swept by Levee alone' using errcode = '42501';
    end if;
    update public.levee_inbound i set payload = null
      where i.source = p_source and i.state <> 'pending' and i.payload is not null and i.settled_at <= clock_timestamp() - p_replay;
    delete from public.levee_inbound_decision d using public.levee_inbound i
      where d.receipt = i.id and i.source = p_source and i.state <> 'pending' and i.payload is null;
    delete from public.levee_idempotency k using public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null
        and starts_with(k.key, 'inbound' || chr(31) || i.id::text || chr(31));
    delete from public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null and i.last_received_at <= clock_timestamp() - p_retain;
  end $$;
-- Whether the transaction may see a delivery: the platform; the delivery's scope; or, at its parent's level, its parent's.
create or replace function public.levee_inbound_visible(r public.levee_inbound) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select public.levee_platform()
           or (r.bound_scope is not null and r.bound_scope = public.levee_scope())
           or (r.bound_parent is not null and public.levee_parent_level() and r.bound_parent = public.levee_parent()) $$;
-- A source's deliveries the transaction may see, received since p_since, oldest first; never a payload.
create or replace function public.levee_inbound_list(p_source text, p_since timestamptz, p_take integer) returns setof jsonb
  language sql stable security definer set search_path = public, pg_temp
  as $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null)
        from public.levee_inbound r
        where r.source = p_source and r.last_received_at >= p_since and public.levee_inbound_visible(r)
        order by r.received_at, r.id
        limit greatest(p_take, 0) $$;
-- A delivery that didn't process, processed again: a new budget of attempts, what its writes committed and what it
-- decided kept, so it resumes where it was. Only in its own scope, or by the platform (a parent's delivery, since a
-- parent's level writes nothing); its queue the source's, from p_queues.
create or replace function public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
    select * into r from public.levee_inbound i
      where i.id = p_receipt and (public.levee_platform() or (i.bound_scope is not null and i.bound_scope = public.levee_scope()))
      for update;
    if not found then
      return 'not_found';
    end if;
    if r.state = 'pending' then
      return 'unfinished';
    end if;
    if r.state = 'processed' then
      return 'processed';
    end if;
    if r.payload is null then
      return 'expired';
    end if;
    update public.levee_inbound i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
      where i.id = r.id;
    perform public.levee_inbound_enqueue(p_jobs, r.id, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
    return 'replayed';
  end $$;
revoke all on function public.levee_inbound_guard() from public;
revoke all on function public.levee_inbound_enqueue(regclass, uuid, text, integer) from public;
revoke all on function public.levee_inbound_attempt(public.levee_inbound, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_visible(public.levee_inbound) from public;
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
revoke all on function public.levee_inbound_decision(uuid, text) from public;
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer), public.levee_inbound_hold(uuid, regclass, bigint, timestamptz), public.levee_inbound_load(regclass, bigint, timestamptz), public.levee_inbound_decide(uuid, text, text), public.levee_inbound_decision(uuid, text), public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text), public.levee_inbound_stranded(regclass, text), public.levee_inbound_requeue(uuid, regclass, text), public.levee_inbound_sweep(text, interval, interval), public.levee_inbound_list(text, timestamptz, integer), public.levee_inbound_replay(uuid, regclass, jsonb) to %I', public.levee_runtime());
  end if;
end $levee$;
do $levee$
declare installed int := 0;
begin
  if to_regclass('public.oxbow_migration') is not null then
    execute 'select coalesce(max(version), 0) from public.oxbow_migration' into installed;
  end if;
  if installed < 1 then
    -- Oxbow schema version 1
    execute $oxbow$CREATE TYPE public.oxbow_job_state AS ENUM (
    'available',
    'cancelled',
    'completed',
    'discarded',
    'pending',
    'retryable',
    'running',
    'scheduled'
);

CREATE TABLE public.oxbow_job (
    id bigserial PRIMARY KEY,
    state public.oxbow_job_state NOT NULL DEFAULT 'available',
    attempt smallint NOT NULL DEFAULT 0,
    max_attempts smallint NOT NULL DEFAULT 25,
    attempted_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    finalized_at timestamptz,
    scheduled_at timestamptz NOT NULL DEFAULT now(),
    priority smallint NOT NULL DEFAULT 1,
    args jsonb NOT NULL,
    attempted_by text[],
    errors jsonb[],
    kind text NOT NULL,
    metadata jsonb NOT NULL DEFAULT '{}',
    queue text NOT NULL DEFAULT 'default',
    tags varchar(255)[] NOT NULL DEFAULT '{}',
    unique_key bytea,
    unique_states bit(8),
    CONSTRAINT oxbow_job_finalized_or_finalized_at_null CHECK (
        (finalized_at IS NULL AND state NOT IN ('cancelled', 'completed', 'discarded')) OR
        (finalized_at IS NOT NULL AND state IN ('cancelled', 'completed', 'discarded'))
    ),
    CONSTRAINT oxbow_job_max_attempts_is_positive CHECK (max_attempts > 0),
    CONSTRAINT oxbow_job_priority_in_range CHECK (priority >= 1 AND priority <= 4),
    CONSTRAINT oxbow_job_queue_length CHECK (char_length(queue) > 0 AND char_length(queue) < 128),
    CONSTRAINT oxbow_job_kind_length CHECK (char_length(kind) > 0 AND char_length(kind) < 128)
);

CREATE INDEX oxbow_job_kind_idx ON public.oxbow_job USING btree (kind);

CREATE INDEX oxbow_job_finalized_idx ON public.oxbow_job USING btree (state, finalized_at)
    WHERE finalized_at IS NOT NULL;

CREATE INDEX oxbow_job_fetch_idx ON public.oxbow_job USING btree (state, queue, priority, scheduled_at, id);

CREATE INDEX oxbow_job_args_idx ON public.oxbow_job USING gin (args);

CREATE INDEX oxbow_job_metadata_idx ON public.oxbow_job USING gin (metadata);

-- Bit positions match the int the client sends: available = 1, cancelled = 2, ..., scheduled = 128.
CREATE FUNCTION public.oxbow_job_state_in_bitmask(bitmask bit(8), state public.oxbow_job_state)
RETURNS boolean
LANGUAGE sql
IMMUTABLE
AS $$
    SELECT CASE state
        WHEN 'available' THEN get_bit(bitmask, 7)
        WHEN 'cancelled' THEN get_bit(bitmask, 6)
        WHEN 'completed' THEN get_bit(bitmask, 5)
        WHEN 'discarded' THEN get_bit(bitmask, 4)
        WHEN 'pending'   THEN get_bit(bitmask, 3)
        WHEN 'retryable' THEN get_bit(bitmask, 2)
        WHEN 'running'   THEN get_bit(bitmask, 1)
        WHEN 'scheduled' THEN get_bit(bitmask, 0)
        ELSE 0
    END = 1;
$$;

CREATE UNIQUE INDEX oxbow_job_unique_idx ON public.oxbow_job (unique_key)
    WHERE unique_key IS NOT NULL
      AND unique_states IS NOT NULL
      AND public.oxbow_job_state_in_bitmask(unique_states, state);

CREATE UNLOGGED TABLE public.oxbow_leader (
    elected_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    leader_id text NOT NULL,
    name text PRIMARY KEY DEFAULT 'default',
    CONSTRAINT oxbow_leader_name_default CHECK (name = 'default'),
    CONSTRAINT oxbow_leader_leader_id_length CHECK (char_length(leader_id) > 0 AND char_length(leader_id) < 128)
);

CREATE TABLE public.oxbow_queue (
    name text PRIMARY KEY,
    created_at timestamptz NOT NULL DEFAULT now(),
    metadata jsonb NOT NULL DEFAULT '{}',
    paused_at timestamptz,
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE public.oxbow_migration (
    version integer PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);

INSERT INTO public.oxbow_migration (version) VALUES (1);
$oxbow$;
  end if;
  if installed < 2 then
    -- Oxbow schema version 2
    execute $oxbow$-- durable periodic jobs
CREATE TABLE public.oxbow_periodic_job (
    name text PRIMARY KEY,
    registered_in_code boolean NOT NULL DEFAULT false,
    kind text,
    args jsonb,
    options jsonb,
    cron text,
    time_zone text,
    every interval,
    paused_at timestamptz,
    next_run_at timestamptz,
    last_run_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT oxbow_periodic_job_name_length CHECK (char_length(name) > 0 AND char_length(name) < 256),
    CONSTRAINT oxbow_periodic_job_one_schedule CHECK ((cron IS NULL) <> (every IS NULL)),
    CONSTRAINT oxbow_periodic_job_stored_definition CHECK (registered_in_code OR (kind IS NOT NULL AND args IS NOT NULL))
);

CREATE INDEX oxbow_periodic_job_next_run_at_idx ON public.oxbow_periodic_job USING btree (next_run_at)
    WHERE paused_at IS NULL;

-- batches
CREATE TABLE public.oxbow_batch (
    id bigserial PRIMARY KEY,
    created_at timestamptz NOT NULL DEFAULT now(),
    finalized_at timestamptz,
    total integer NOT NULL,
    -- Member outcomes, snapshotted when the batch finishes so they survive the job cleaner.
    completed integer,
    discarded integer,
    cancelled integer,
    -- Callbacks, prepared at insert; the finisher inserts them as jobs.
    on_complete jsonb,
    on_success jsonb,
    on_complete_job_id bigint,
    on_success_job_id bigint,
    CONSTRAINT oxbow_batch_total_not_negative CHECK (total >= 0)
);

CREATE INDEX oxbow_batch_unfinished_idx ON public.oxbow_batch USING btree (id) WHERE finalized_at IS NULL;

CREATE INDEX oxbow_batch_finalized_idx ON public.oxbow_batch USING btree (finalized_at)
    WHERE finalized_at IS NOT NULL;

ALTER TABLE public.oxbow_job ADD COLUMN batch_id bigint;

CREATE INDEX oxbow_job_batch_idx ON public.oxbow_job USING btree (batch_id, state) WHERE batch_id IS NOT NULL;

-- sequences
ALTER TABLE public.oxbow_job ADD COLUMN sequence_key text;

-- Bits: 1 = continue past a cancelled job, 2 = past a discarded one. NULL halts on both.
ALTER TABLE public.oxbow_job ADD COLUMN sequence_continue_on smallint;

-- The oldest pending job of each sequence: the next one to promote.
CREATE INDEX oxbow_job_sequence_pending_idx ON public.oxbow_job (sequence_key, id)
    WHERE state = 'pending' AND sequence_key IS NOT NULL;

-- At most one live job per sequence. Promotion is the only way in, and concurrent promoters that race lose here.
CREATE UNIQUE INDEX oxbow_job_sequence_live_idx ON public.oxbow_job (sequence_key)
    WHERE state IN ('available', 'retryable', 'running', 'scheduled') AND sequence_key IS NOT NULL;

-- Cancelled and discarded jobs, which may halt their sequence.
CREATE INDEX oxbow_job_sequence_failed_idx ON public.oxbow_job (sequence_key)
    WHERE state IN ('cancelled', 'discarded') AND sequence_key IS NOT NULL;

-- partitioned concurrency limits

-- The partition key that queue concurrency limits apply to. NULL is unlimited.
ALTER TABLE public.oxbow_job ADD COLUMN partition_key text
    CONSTRAINT oxbow_job_partition_key_length CHECK (char_length(partition_key) > 0 AND char_length(partition_key) < 256);

-- Running jobs per (queue, key), counted by every limited fetch. Running rows are few, so this stays small.
CREATE INDEX oxbow_job_partition_idx ON public.oxbow_job USING btree (queue, partition_key)
    WHERE state = 'running' AND partition_key IS NOT NULL;

-- rate limiting

-- The queue's GCRA theoretical arrival time: a start is allowed once it is within the burst tolerance of now().
ALTER TABLE public.oxbow_queue ADD COLUMN rate_limit_tat timestamptz;

-- The same, per (queue, partition key). A row whose tat has passed is the same as no row, so maintenance deletes them.
CREATE TABLE public.oxbow_rate_limit (
    queue text NOT NULL,
    partition_key text NOT NULL,
    tat timestamptz NOT NULL,
    PRIMARY KEY (queue, partition_key)
);

INSERT INTO public.oxbow_migration (version) VALUES (2);
$oxbow$;
  end if;
  if installed < 3 then
    -- Oxbow schema version 3
    execute $oxbow$-- GIN never removes an entry once a key has been indexed: vacuum empties its posting list and leaves it in place. Every
-- distinct value ever written to args or metadata (IDs, outputs, heartbeat times) stays in these indexes, so they grow
-- with every job inserted, not with the jobs kept, until a REINDEX. Nothing in Oxbow queries args by containment, and a
-- metadata filter scans only the retained rows.
DROP INDEX IF EXISTS public.oxbow_job_args_idx;
DROP INDEX IF EXISTS public.oxbow_job_metadata_idx;

-- job steps

-- A step's recorded result. The first one recorded wins, and it goes with its job.
CREATE TABLE public.oxbow_job_step (
    job_id bigint NOT NULL REFERENCES public.oxbow_job (id) ON DELETE CASCADE,
    name text NOT NULL,
    output jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (job_id, name),
    CONSTRAINT oxbow_job_step_name_length CHECK (char_length(name) > 0 AND char_length(name) < 256)
);

INSERT INTO public.oxbow_migration (version) VALUES (3);
$oxbow$;
  end if;
end $levee$;
-- Levee: the app's role enqueues, and sees only what its own transaction enqueued
alter table public.oxbow_job add column if not exists levee_enqueued_in xid8;
alter table public.oxbow_job alter column levee_enqueued_in set default pg_current_xact_id();
alter table public.oxbow_job enable row level security;
alter table public.oxbow_job no force row level security;

-- Who enqueued a job, as [subject, system, scope, unscoped]: what its stamp says, or, for one of Levee's envelopes queued
-- before stamps, what the envelope Postgres can read says, under whatever naming its serializer used. A field written
-- twice under two namings names no one, and neither does a sealed envelope queued before stamps.
create or replace function public.levee_oxbow_field(args jsonb, name text) returns jsonb
  language sql immutable set search_path = pg_catalog as $$
  select case when jsonb_typeof(args) = 'object'
    then (select case when count(*) = 1 then (array_agg(value))[1] end from jsonb_each(args) where lower(key) = name) end
  $$;
create or replace function public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) returns jsonb
  language sql immutable set search_path = pg_catalog, public as $$
  select case
    when metadata ? 'levee:by' then jsonb_build_array(metadata -> 'levee:by' -> 'subject', metadata -> 'levee:by' -> 'system',
      coalesce(metadata -> 'levee:by' -> 'scope', 'null'), coalesce(metadata -> 'levee:by' -> 'unscoped', 'false'))
    when kind in ('levee_operation', 'levee_process') and jsonb_typeof(args) = 'object' then jsonb_build_array(
      public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
      coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
  end
  $$;
revoke all on function public.levee_oxbow_caller(text, jsonb, jsonb) from public;

-- Earlier shapes of what follows, so a guard run again leaves none behind.
drop function if exists public.levee_oxbow_live_job(bytea);
drop function if exists public.levee_oxbow_live_job(bytea, bytea);

-- The live job of the same caller a unique insert meets: by its key, or, queued before Levee partitioned keys, by the
-- key Oxbow computed, once the job is known to be that caller's. The lock makes a concurrent insert of the same key
-- wait, then find the first once it commits.
create or replace function public.levee_oxbow_live_job(key bytea, computed bytea, caller jsonb) returns bigint
  language plpgsql security definer set search_path = pg_catalog, public as $$
  begin
    perform pg_advisory_xact_lock(1818588773, hashtext(encode(key, 'hex')));
    return (select id from public.oxbow_job
            where (unique_key = key or (unique_key = computed and public.levee_oxbow_caller(kind, args, metadata) = caller))
              and unique_states is not null and public.oxbow_job_state_in_bitmask(unique_states, state)
            order by unique_key = key desc
            limit 1);
  end $$;
revoke all on function public.levee_oxbow_live_job(bytea, bytea, jsonb) from public;

-- As the owner, on every insert. A unique key is partitioned by who enqueued it, so one caller's key never meets
-- another's job. Only an enqueue the insert policy admits whole (the caller the unit of work set, a job waiting to run
-- in nothing shared) is looked up: a live duplicate of that caller's its own transaction didn't insert is skipped, its
-- id left for Levee's insert middleware. Anything else goes on to Oxbow's ON CONFLICT and the policy, which refuses it
-- before the conflict arbiter runs.
create or replace function public.levee_oxbow_enqueue() returns trigger
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    mark text := NEW.metadata ->> 'levee:enqueue';
    computed bytea := NEW.unique_key;
    live bigint;
  begin
    if mark is not null then
      NEW.metadata := NEW.metadata - 'levee:enqueue';
    end if;
    if NEW.unique_key is not null and NEW.metadata ? 'levee:by' then
      NEW.unique_key := sha256(NEW.unique_key || convert_to(public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata)::text, 'UTF8'));
    end if;
    if NEW.unique_key is null or NEW.unique_states is null
       or not coalesce(public.levee_oxbow_admits(NEW.levee_enqueued_in, NEW.state::text, NEW.batch_id, NEW.sequence_key,
         NEW.sequence_continue_on, NEW.partition_key, NEW.kind, NEW.args, NEW.metadata), false) then
      return NEW;
    end if;
    live := public.levee_oxbow_live_job(NEW.unique_key, computed, public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata));
    if live is null
       or exists (select 1 from public.oxbow_job where id = live and unique_key = NEW.unique_key and levee_enqueued_in = pg_current_xact_id()) then
      return NEW;
    end if;
    if mark is null then
      raise exception 'A live job with this unique key exists, and this role can''t see it to return it'
        using errcode = 'unique_violation', hint = 'Enqueue through Levee''s IJobs, which names the duplicate.';
    end if;
    perform set_config('levee.oxbow_skipped', coalesce(current_setting('levee.oxbow_skipped', true), '') || mark || '=' || live || ';', true);
    return null;
  end $$;
revoke all on function public.levee_oxbow_enqueue() from public;
drop trigger if exists levee_oxbow_enqueue on public.oxbow_job;
create trigger levee_oxbow_enqueue before insert on public.oxbow_job for each row execute function public.levee_oxbow_enqueue();

-- A process's write, or an operation's job's unit, held to its attempt in its own transaction: the share lock lasts as
-- that transaction does, and the rescuer and the completer wait on it. Only for the job's own caller, where it may act:
-- any other call, or an attempt no longer running, raises LVJ01 alike, and locks nothing.
create or replace function public.levee_oxbow_hold_attempt(job bigint, attempted timestamptz) returns void
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    held boolean;
  begin
    select coalesce(public.levee_oxbow_runs_as(j.kind, public.levee_oxbow_caller(j.kind, j.args, j.metadata), holding => true), false)
      into held from public.oxbow_job j where j.id = job and j.state = 'running' and j.attempted_at = attempted;
    if coalesce(held, false) then
      perform 1 from public.oxbow_job where id = job and state = 'running' and attempted_at = attempted for share;
      held := found;
    end if;
    if not coalesce(held, false) then
      raise exception 'Job %''s attempt from % is no longer the one running', job, attempted using errcode = 'LVJ01';
    end if;
  end $$;
revoke all on function public.levee_oxbow_hold_attempt(bigint, timestamptz) from public;
do $levee$
begin
  if to_regclass('public.levee_process_job_table') is not null then
    insert into public.levee_process_job_table (job_table) values ('"public"."oxbow_job"'::regclass) on conflict do nothing;
  end if;
end $levee$;
