-- Levee: scope functions and the audit
do $levee$ begin perform pg_advisory_xact_lock(hashtextextended('levee_credential_leads', 0)); end $levee$;
create or replace function public.levee_scope() returns text language sql stable
  as $$ select case
    when coalesce(current_setting('levee.membered', true), '') = 'on'
      and coalesce(current_setting('levee.member', true), '')
        is distinct from '=' || split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1)
      then ''
    else coalesce(current_setting('levee.scope', true), '') end $$;
create or replace function public.levee_platform() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.platform', true), '') = 'on'
    and coalesce(current_setting('levee.membered', true), '') <> 'on' $$;
do $levee$ begin
  execute 'revoke all on function public.levee_scope(), public.levee_platform() from public';
  if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
             where p.oid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
               and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
    raise exception 'PUBLIC may still run public.levee_scope() or public.levee_platform(), which every policy reads the scope through, so a login granted a table could read every scope''s rows'
      using hint = 'Fix: as the role that granted it, revoke execute on function public.levee_scope(), public.levee_platform() from public; as their owner, run this again.';
  end if;
end $levee$;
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
do $levee$ begin perform pg_advisory_xact_lock(hashtextextended('levee_credential_leads', 0)); end $levee$;
create table if not exists public.levee_membership (
  partition text not null check (partition <> ''),
  subject text not null check (subject <> ''),
  role text not null check (role <> ''),
  granted_at timestamptz not null default now(),
  primary key (partition, subject)
);
create index if not exists levee_membership_subject on public.levee_membership (subject);
revoke all on table public.levee_membership from public;
create or replace function public.levee_scope() returns text language sql stable
  as $$ select case
    when coalesce(current_setting('levee.membered', true), '') = 'on'
      and coalesce(current_setting('levee.member', true), '')
        is distinct from '=' || split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1)
      then ''
    else coalesce(current_setting('levee.scope', true), '') end $$;
create or replace function public.levee_platform() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.platform', true), '') = 'on'
    and coalesce(current_setting('levee.membered', true), '') <> 'on' $$;
do $levee$ begin
  execute 'revoke all on function public.levee_scope(), public.levee_platform() from public';
  if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
             where p.oid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
               and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
    raise exception 'PUBLIC may still run public.levee_scope() or public.levee_platform(), which every policy reads the scope through, so a login granted a table could read every scope''s rows'
      using hint = 'Fix: as the role that granted it, revoke execute on function public.levee_scope(), public.levee_platform() from public; as their owner, run this again.';
  end if;
end $levee$;
-- A member's role in the transaction's partition, pinning the transaction to it; null, pinning nothing, when they hold
-- none or the transaction isn't a member's in a partition. Read from levee.scope itself: levee_scope() answers none
-- until this pins it.
create or replace function public.levee_membership_pin() returns text language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform() or v_partition = '' or v_subject = '' then
      return null;
    end if;
    if current_setting('transaction_read_only') = 'on' then
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject;
    else
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    end if;
    if v_role is not null then
      perform set_config('levee.member', '=' || v_partition, true);
    end if;
    return v_role;
  end $$;
-- The members of the transaction's partition.
create or replace function public.levee_membership_list() returns table (subject text, role text) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select m.subject, m.role from public.levee_membership m
        where not public.levee_platform() and public.levee_scope() <> ''
          and m.partition = split_part(public.levee_scope(), ':', 1)
        order by m.subject $$;
-- The calling member's own partitions: only in a member's transaction, only its own subject's rows.
create or replace function public.levee_membership_mine() returns table (partition text, role text) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select m.partition, m.role from public.levee_membership m
        where coalesce(current_setting('levee.membered', true), '') = 'on'
          and coalesce(current_setting('levee.scope', true), '') = '' and not public.levee_platform()
          and coalesce(current_setting('levee.parent_member', true), '') = ''
          and m.subject = coalesce(current_setting('levee.subject', true), '')
        order by m.partition $$;
-- One change to a partition's memberships at a time, until its transaction ends: each then counts the top role's
-- holders as every change before it committed them, a row a change inserted included.
create or replace function public.levee_membership_turn(p_partition text) returns void language sql volatile
  set search_path = public, pg_temp
  as $$ select pg_advisory_xact_lock(hashtextextended('levee_membership:' || p_partition, 0)) $$;
-- Who may change a partition's memberships: a write in that partition, never the platform's across every scope.
create or replace function public.levee_membership_partition() returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'A membership is changed in a partition''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A membership is changed in a write' using errcode = '25006';
    end if;
    return split_part(public.levee_scope(), ':', 1);
  end $$;
-- p_subject a member of the transaction's partition as p_role, after the partition's turn, leaving it a holder of p_top,
-- its own or through its parent.
create or replace function public.levee_membership_grant(p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_partition();
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    insert into public.levee_membership as m (partition, subject, role) values (v_partition, p_subject, p_role)
      on conflict (partition, subject) do update set role = excluded.role,
        granted_at = case when m.role = excluded.role then m.granted_at else now() end;
    if not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;
-- p_subject no longer a member of the transaction's partition: false when it wasn't one.
create or replace function public.levee_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_partition();
  declare v_was text;
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    delete from public.levee_membership m where m.partition = v_partition and m.subject = p_subject returning m.role into v_was;
    if v_was = p_top and not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;
revoke all on function public.levee_membership_pin() from public;
revoke all on function public.levee_membership_list() from public;
revoke all on function public.levee_membership_mine() from public;
revoke all on function public.levee_membership_partition() from public;
revoke all on function public.levee_membership_turn(text) from public;
revoke all on function public.levee_membership_grant(text, text, text) from public;
revoke all on function public.levee_membership_revoke(text, text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_pin(), public.levee_membership_list(), public.levee_membership_mine(), public.levee_membership_grant(text, text, text), public.levee_membership_revoke(text, text) to %I', public.levee_runtime());
  end if;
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
    -- A member's transaction its membership didn't pin reads no partition, so no parent either, whatever is pinned;
    -- at a parent's level, only the parent its membership there pinned.
    when coalesce(current_setting('levee.membered', true), '') = 'on' and public.levee_scope() = '' then
      case when coalesce(current_setting('levee.scope', true), '') = ''
        and length(coalesce(current_setting('levee.parent_member', true), '')) > 1
        and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
      then substr(current_setting('levee.parent', true), 2) end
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
    union all
    -- A key's own text is how the mapping holds it: a type that prints one value more than one way would map it twice.
    select s.relation::text || '.' || a.attname || ' is ' || pg_catalog.format_type(a.atttypid, a.atttypmod) || ', which holds no key in one spelling'
    from public.levee_scope_parents_source s
    join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname in (s.partition_column, s.parent_column)
    where a.atttypid not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype)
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
        execute format('select array_agg(%1$I::text collate "C") from new_rows', s.partition_column) into v_touched;
      elsif tg_op = 'UPDATE' then
        execute format('select array_agg(p) from (select %1$I::text collate "C" p from old_rows union select %1$I::text collate "C" from new_rows) t', s.partition_column)
          into v_touched;
      else
        execute format('select array_agg(%1$I::text collate "C") from old_rows', s.partition_column) into v_touched;
      end if;
      -- Before any of the mapping's rows, in one order: a founding takes the same lock shared before it reads the
      -- mapping, so a partition mapped as it's founded is one or the other, never both.
      perform pg_advisory_xact_lock(hashtextextended('levee_scope_parent:' || t.p, 0))
        from (select distinct p from unnest(v_touched) p where p is not null order by p) t;
      perform set_config('levee.platform', 'on', true);
      execute format('select string_agg(%1$I::text, '', '') from %3$s where %1$I::text = any ($1) and %1$I::text collate "C" = any ($1) and nullif(%2$I::text, '''') is null',
        s.partition_column, s.parent_column, s.relation) into v_empty using v_touched;
      if v_empty is not null then
        raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
      end if;
      -- Taken for update, in one order: a write a caller held to a parent sends holds its partition's row for share from
      -- its pin to its commit, so a move waits for it, never lands between its pin and its claims.
      perform 1 from public.levee_scope_parent m where m.partition = any (v_touched) order by m.partition for update;
      execute format('select coalesce(array_agg(%1$I::text), ''{}''), coalesce(array_agg(%2$I::text), ''{}'') from %3$s where %1$I::text = any ($1) and %1$I::text collate "C" = any ($1)',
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
-- rather than guessed when row-level security would hide a job from the owner, which would read as gone. Every
-- key past its lifetime goes with them (0.8.0), so an app whose processes work a queue runs no sweep of its own.
create or replace function public.levee_idempotency_sweep_processes(p_jobs regclass)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_table text;
  declare v_now timestamptz := clock_timestamp();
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
    delete from public.levee_idempotency i
      where (public.levee_platform() or i.scope = public.levee_scope()) and i.expires_at <= v_now;
    -- Quotas' windows long ended (0.9.0), where the schema keeps any and this function's owner may remove them.
    if to_regclass('public.levee_quota') is not null and has_table_privilege('public.levee_quota', 'delete') then
      delete from public.levee_quota q where q.expires_at <= v_now;
    end if;
    -- Invitations long ended go with them, where the schema keeps any, and once markers past their keeping.
    if public.levee_platform() and to_regprocedure('public.levee_invitation_sweep()') is not null then
      perform public.levee_invitation_sweep();
    end if;
    if public.levee_platform() and to_regprocedure('public.levee_once_sweep(regclass)') is not null then
      perform public.levee_once_sweep(p_jobs);
    end if;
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
-- The third-party client a delegate's write was made through, beside the member it acted for (0.9.1).
alter table public.levee_audit add column if not exists client text;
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
-- A drain's pass (0.11.0): the snapshot it reads up to, the last record it delivered and its batch in flight. What
-- commits past a transaction still running is read without waiting for it, and that transaction's records once it
-- commits. txid, id and since move only as a pass ends, so they stay what a worker from before reads by.
alter table public.levee_event_cursor
  add column if not exists pass pg_snapshot,
  add column if not exists pass_txid xid8,
  add column if not exists pass_id uuid,
  add column if not exists pass_pending_txid xid8,
  add column if not exists pass_pending_id uuid;
-- A pass's place and its batch in flight each a record's (txid, id), and neither without the pass's snapshot: a pass
-- cleared by hand is cleared whole, or not at all.
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_event_cursor'::regclass and c.conname = 'levee_event_cursor_pass') then
    alter table public.levee_event_cursor add constraint levee_event_cursor_pass
      check ((pass_txid is null) = (pass_id is null) and (pass_pending_txid is null) = (pass_pending_id is null)
        and (pass is not null or (pass_txid is null and pass_pending_txid is null)));
  end if;
end $levee$;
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
-- The parent a member's write at its level changed (0.10.0), from the pin alone, never the input: its scope is no one's.
alter table public.levee_audit add column if not exists parent text;
-- The stamps beyond the first five are one object (p_facts), so a stamp a later release adds is a member, not a signature.
create or replace function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb,
  p_facts jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$
    insert into public.levee_audit (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
        ui, parent, client)
      values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
        p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui',
        nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), p_facts->>'client');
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
create table if not exists public.levee_event_replay (
  drain text not null,
  event_id text not null,
  requested_at timestamptz not null default now(),
  pending boolean not null default false,
  primary key (drain, event_id),
  foreign key (drain, event_id) references public.levee_event_rejected (drain, event_id) on delete cascade
);
-- The batch pending for the drain and source, or, with none, the next p_size asked, marked pending first: fresh says
-- which, since only a fresh batch is still to be decided on.
create or replace function public.levee_event_replay_take(p_drain text, p_source text, p_size integer)
  returns table (event_id text, event jsonb, fresh boolean) language plpgsql security definer set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  declare v_fresh boolean := false;
  begin
    -- An earlier worker is refused here too, since a replay is the first thing its run delivers.
    if exists (select 1 from public.levee_event_cursor c where c.drain = p_drain and c.pass is not null) then
      if coalesce(current_setting('levee.drain_passes', true), '') <> 'on' then
            raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', p_drain
              using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
          end if;
    end if;
    -- A pass's batch in flight is delivered again first, whichever worker runs the drain.
    if exists (select 1 from public.levee_event_cursor c where c.drain = p_drain and c.pass_pending_txid is not null) then
      return;
    end if;
    if not exists (select 1 from public.levee_event_replay q join public.levee_event_rejected r on r.drain = q.drain and r.event_id = q.event_id
                   where q.drain = p_drain and r.source = p_source and q.pending) then
      update public.levee_event_replay q set pending = true
        where q.drain = p_drain and q.event_id in (
          select n.event_id from public.levee_event_replay n
            join public.levee_event_rejected r on r.drain = n.drain and r.event_id = n.event_id
          where n.drain = p_drain and r.source = p_source
          order by n.requested_at, n.event_id limit p_size);
      v_fresh := true;
    end if;
    return query select q.event_id, r.event, v_fresh from public.levee_event_replay q
      join public.levee_event_rejected r on r.drain = q.drain and r.event_id = q.event_id
      where q.drain = p_drain and r.source = p_source and q.pending
      order by q.event_id;
  end $$;
-- Only what was asked is settled. Delivered, or no longer the drain's (no reason): no longer rejected. Rejected again:
-- at rest with its new reason, the event as it was first kept, until the owner asks again.
create or replace function public.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text)
  returns void language sql security definer set search_path = public, pg_temp
  as $$
    update public.levee_event_rejected r set reason = p_reason, at = now()
      from public.levee_event_replay q
      where p_reason is not null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_rejected r
      using public.levee_event_replay q
      where p_reason is null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_replay where drain = p_drain and event_id = any (p_event_ids);
  $$;
-- Postgres grants a new function to PUBLIC: these run as the owner, so only a drain's role may call them (LeveeSchema.DrainGrants).
revoke all on function public.levee_event_replay_take(text, text, integer) from public;
revoke all on function public.levee_event_replay_settle(text, text[], text) from public;
-- A worker from before 0.11.0 reads below the oldest running transaction and would advance over a pass's place: it's
-- refused while a pass is open, here and at the replay's take, before it delivers anything, and runs again where it may. Made last, in one statement:
-- a drain reads by passes once this trigger exists, so everything a pass needs, the replay's wait included, is in place.
create or replace function public.levee_event_cursor_passes() returns trigger
  language plpgsql set search_path = public, pg_temp
  as $$
  begin
    if NEW.pass is not null then
      if coalesce(current_setting('levee.drain_passes', true), '') <> 'on' then
            raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', NEW.drain
              using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
          end if;
    end if;
    return NEW;
  end $$;
revoke all on function public.levee_event_cursor_passes() from public;
create or replace trigger levee_event_cursor_passes before update on public.levee_event_cursor
  for each row execute function public.levee_event_cursor_passes();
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
-- The origin of the tenant's endpoint it went to, never its path: null for every send from before, and any to a provider's own address.
alter table public.levee_billed_send add column if not exists origin text;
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
drop function if exists public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text);
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid, p_origin text)
  returns uuid language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_id uuid;
  begin
    if p_scope is distinct from v_scope then
      raise exception 'A billed send is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- The id of the row the insert made, none when something skipped it (a trigger of anyone's): the send isn't made then.
    insert into public.levee_billed_send (id, at, scope, subject, operation, provider, action, connection, retry_of, origin)
      values (p_id, now(), v_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin)
      returning id into v_id;
    -- Counted in no read's generation: a read of the record (IBilledSends) keeps nothing, and a kept read that
    -- made the send isn't dropped by its own record.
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
    return found;
  end $$;
-- alpha.6's, alpha.6.1's and 0.9.0's writers, kept as ones that name no connection, no send retried or no endpoint's
-- origin: an instance of any still running as the owner upgrades (a rolling deploy) records its sends, and one that
-- restarts finds the writer its start check asks for.
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null) $$;
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, null, null) $$;
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, null, null, null) $$;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text) from public;
revoke all on function public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text), '
      || 'public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
      || 'public.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
      || 'public.levee_billed_send_begin(uuid, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_once (
  id uuid primary key,
  scope text,
  effect text not null,
  key text not null,
  state text not null check (state in ('pending', 'landed', 'unsent')),
  connection text,
  origin text,
  claim uuid,
  claimed_until timestamptz,
  handed_at timestamptz,
  resend_after timestamptz,
  turn bigint not null default 0,
  at timestamptz not null,
  ended_at timestamptz,
  expires_at timestamptz,
  job_table regclass,
  job_id bigint,
  constraint levee_once_effect unique nulls not distinct (scope, effect, key)
);
create index if not exists levee_once_expires_at on public.levee_once (expires_at) where expires_at is not null;
create index if not exists levee_once_job on public.levee_once (job_table, job_id) where job_id is not null;
create index if not exists levee_once_pending on public.levee_once (at, id) where state = 'pending';
alter table public.levee_once enable row level security;
alter table public.levee_once force row level security;
-- Read as the billed sends are; written by the writers below alone, each holding itself to the transaction's scope,
-- and settled and swept by the platform alone.
drop policy if exists levee_once_read on public.levee_once;
create policy levee_once_read on public.levee_once for select
  using (public.levee_platform() or (scope = public.levee_scope() and not public.levee_parent_level()));
drop policy if exists levee_once_insert on public.levee_once;
create policy levee_once_insert on public.levee_once for insert
  with check (scope is not distinct from public.levee_billed_send_scope());
drop policy if exists levee_once_update on public.levee_once;
create policy levee_once_update on public.levee_once for update
  using (public.levee_platform() or scope is not distinct from public.levee_billed_send_scope())
  with check (public.levee_platform() or scope is not distinct from public.levee_billed_send_scope());
drop policy if exists levee_once_delete on public.levee_once;
create policy levee_once_delete on public.levee_once for delete using (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_once'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_once'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_once'::regclass);
end $levee$;

-- The marker made and claimed, or how it was found. Unsent, or claimed and never handed over by a run whose lease
-- ran out, it's taken over: nothing of it reached anyone. Handed over and held no longer, it's the caller's to
-- reconcile, by a read, before anything is sent again.
create or replace function public.levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text,
  p_lease interval, p_job_table regclass, p_job bigint) returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_now timestamptz := clock_timestamp();
  declare v_claim uuid := gen_random_uuid();
  declare m public.levee_once;
  begin
    if p_scope is distinct from v_scope or public.levee_parent_level() then
      raise exception 'A once marker is kept in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- Again only where the marker went between the insert and its read (swept).
    loop
      insert into public.levee_once (id, scope, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
        values (gen_random_uuid(), v_scope, p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
        on conflict on constraint levee_once_effect do nothing
        returning * into m;
      if found then
        return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
      end if;
      select * into m from public.levee_once o
        where o.scope is not distinct from v_scope and o.effect = p_effect and o.key = p_key for update;
      exit when found;
    end loop;
    if m.state = 'landed' then
      return jsonb_build_object('found', 'landed', 'id', m.id, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
    end if;
    if m.state = 'pending' and m.claimed_until > v_now then
      return jsonb_build_object('found', 'in_flight', 'id', m.id, 'turn', m.turn);
    end if;
    if m.state = 'unsent' or m.handed_at is null then
      update public.levee_once set state = 'pending', connection = p_connection, origin = p_origin, claim = v_claim,
        claimed_until = v_now + p_lease, handed_at = null, ended_at = null, expires_at = null, job_table = p_job_table, job_id = p_job,
        turn = turn + 1
        where id = m.id returning turn into m.turn;
      return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
    end if;
    return jsonb_build_object('found', 'reconcile', 'id', m.id, 'claim', m.claim, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
  end $$;
-- The claim held as something of it is handed over, with a lease that outlasts the hand-off's answer: false once lost.
-- Nothing is sent again under it before p_wait has passed, however its claim ends: the hand-off may still be at the
-- vendor until then.
create or replace function public.levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval) returns boolean
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    update public.levee_once set handed_at = clock_timestamp(), claimed_until = greatest(claimed_until, clock_timestamp() + p_lease),
      resend_after = greatest(resend_after, clock_timestamp() + p_wait), turn = turn + 1
      where id = p_id and claim = p_claim and state = 'pending' and claimed_until > clock_timestamp()
        and scope is not distinct from public.levee_billed_send_scope();
    return found;
  end $$;
-- A marker found to reconcile, claimed once its read said absent: only as it was found, held by no run, and past the
-- wait of its every hand-off.
create or replace function public.levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint)
  returns uuid
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_claim uuid := gen_random_uuid();
  begin
    update public.levee_once set claim = v_claim, claimed_until = clock_timestamp() + p_lease, handed_at = null,
      job_table = p_job_table, job_id = p_job, turn = turn + 1
      where id = p_id and turn = p_turn and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp())
        and (resend_after is null or resend_after <= clock_timestamp())
        and scope is not distinct from public.levee_billed_send_scope();
    return case when found then v_claim end;
  end $$;
-- The marker's end under its claim, its claim let go; with none, a marker no run holds, found landed by its read.
create or replace function public.levee_once_end(p_id uuid, p_claim uuid, p_state text) returns boolean
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    if p_state is null or p_state not in ('pending', 'landed', 'unsent') or (p_claim is null and p_state <> 'landed') then
      raise exception 'A once marker ends pending, landed or unsent under its claim, or landed by its read' using errcode = '22023';
    end if;
    update public.levee_once set state = p_state, claim = null, claimed_until = null, turn = turn + 1,
      ended_at = case when p_state = 'pending' then null else clock_timestamp() end,
      expires_at = case when p_state = 'pending' then null else clock_timestamp() + interval '30 days' end
      where id = p_id and state = 'pending' and scope is not distinct from public.levee_billed_send_scope()
        and (claim = p_claim or (p_claim is null and (claimed_until is null or claimed_until <= clock_timestamp())));
    return found;
  end $$;
-- The platform's operator, in its own operation's transaction: a pending marker no run holds, as the vendor's side says.
create or replace function public.levee_once_settle(p_id uuid, p_landed boolean) returns boolean
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'A once marker is settled by the platform alone' using errcode = '42501';
    end if;
    update public.levee_once set state = case when p_landed then 'landed' else 'unsent' end, claim = null, claimed_until = null,
      turn = turn + 1, ended_at = clock_timestamp(), expires_at = clock_timestamp() + interval '30 days'
      where id = p_id and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp());
    return found;
  end $$;
-- Markers past their keeping, as the platform sweeps them: one made in a job's run once its job's end is recorded (it
-- says whether the effect may have reached), or once its row in p_jobs, a table its caller holds to the owner's, is gone.
create or replace function public.levee_once_sweep(p_jobs regclass) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'Once markers are swept by the platform alone' using errcode = '42501';
    end if;
    delete from public.levee_once o where o.expires_at <= clock_timestamp()
      and (o.job_id is null or exists (select 1 from public.levee_job_end e where e.job_table = o.job_table and e.job_id = o.job_id));
    if p_jobs is not null then
      execute format('delete from public.levee_once o where o.expires_at <= clock_timestamp() and o.job_table = $1 '
        || 'and not exists (select 1 from %s j where j.id = o.job_id)', p_jobs) using p_jobs;
    end if;
  end $$;
revoke all on function public.levee_once_claim(text, text, text, text, text, interval, regclass, bigint) from public;
revoke all on function public.levee_once_hand(uuid, uuid, interval, interval) from public;
revoke all on function public.levee_once_reclaim(uuid, bigint, interval, regclass, bigint) from public;
revoke all on function public.levee_once_end(uuid, uuid, text) from public;
revoke all on function public.levee_once_settle(uuid, boolean) from public;
revoke all on function public.levee_once_sweep(regclass) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_once_claim(text, text, text, text, text, interval, regclass, bigint), public.levee_once_hand(uuid, uuid, interval, interval), public.levee_once_reclaim(uuid, bigint, interval, regclass, bigint), public.levee_once_end(uuid, uuid, text), public.levee_once_settle(uuid, boolean) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_oauth_grant (
  scope text not null,
  provider text not null,
  connection text not null,
  consent bigint not null default 0,
  pending bigint,
  generation bigint not null default 0,
  issuance bigint not null default 0,
  state text not null default 'none' check (state in ('none', 'connected', 'refreshing', 'spent')),
  access_token bytea,
  access_until timestamptz,
  refresh_token bytea,
  claim uuid,
  claimed_until timestamptz,
  ended_claim uuid,
  updated_at timestamptz not null default now(),
  primary key (scope, provider, connection)
);
alter table public.levee_oauth_grant add column if not exists partitioned boolean not null default false;
-- One grant per row and provider, whatever home a caller names: a second is refused, never kept beside it.
create unique index if not exists levee_oauth_grant_connection on public.levee_oauth_grant (provider, connection);
create table if not exists public.levee_oauth_grant_retired (
  connection text primary key,
  at timestamptz not null default now()
);
create table if not exists public.levee_oauth_code (
  provider text not null,
  digest bytea not null check (octet_length(digest) = 32),
  scope text not null,
  connection text not null,
  at timestamptz not null default now(),
  primary key (provider, digest)
);
revoke all on table public.levee_oauth_grant from public;
revoke all on table public.levee_oauth_code from public;
revoke all on table public.levee_oauth_grant_retired from public;
do $levee$
begin
  if to_regtype('public.levee_oauth_verdict') is null then
    create type public.levee_oauth_verdict as enum ('send', 'claimed', 'wait', 'released', 'superseded', 'required');
  end if;
  if to_regtype('public.levee_oauth_ask') is null then
    create type public.levee_oauth_ask as enum ('send', 'hand', 'end');
  end if;
  if to_regtype('public.levee_oauth_refresh_outcome') is null then
    create type public.levee_oauth_refresh_outcome as enum ('refreshed', 'unsent', 'spent');
  end if;
end $levee$;
drop function if exists public.levee_oauth_grant_read(text, text, text);
drop function if exists public.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval);
drop function if exists public.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval, boolean);
drop function if exists public.levee_oauth_refresh_end(text, text, text, uuid, text, bytea, interval, bytea);
drop function if exists public.levee_oauth_refresh_end(text, text, text, uuid, bigint, text, bytea, interval, bytea);
drop function if exists public.levee_oauth_consent_begin(text, text, text, bytea);
drop function if exists public.levee_oauth_consent_end(text, text, text, bigint, bytea, interval, bytea);
drop function if exists public.levee_oauth_disconnect(text, text, text);

-- The transaction's scope, as the caller named it: never the platform's, and never a parent's level, where no grant is kept.
create or replace function public.levee_oauth_grant_scope(p_scope text) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_parent_level() then
      raise exception 'A connection''s OAuth grant is kept in one scope, not a platform''s or a parent''s' using errcode = '42501';
    end if;
    if p_scope is distinct from public.levee_scope() then
      raise exception 'A connection''s OAuth grant is kept in its own transaction''s scope, not %', coalesce(p_scope, 'none') using errcode = '42501';
    end if;
    return p_scope;
  end $$;
-- How the row's table is isolated, proven from its policy as Levee's installers write it (InboundRootIsolation's proof):
-- forced row-level security, one policy alone, levee_scope, for every command, permissive, to public, depending on
-- levee_platform(), levee_scope() and one column of its own table and nothing else, its predicate exactly one that
-- EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation prints for that column. Never as a caller says:
-- true where every subscope of a partition shares the table's rows.
create or replace function public.levee_oauth_grant_kind(p_schema text, p_table text) returns boolean language plpgsql stable security definer
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
  declare v_relation oid := to_regclass(format('%I.%I', p_schema, p_table));
  declare v_policy oid;
  declare v_using text;
  declare v_column text;
  declare v_type text;
  declare v_owner text;
  declare v_scope text;
  begin
    select p.oid, pg_catalog.pg_get_expr(p.polqual, p.polrelid) into v_policy, v_using
      from pg_catalog.pg_policy p join pg_catalog.pg_class c on c.oid = p.polrelid
      where p.polrelid = v_relation and p.polname = 'levee_scope' and p.polcmd = '*' and p.polpermissive and p.polroles = '{0}'::oid[]
        and c.relrowsecurity and c.relforcerowsecurity
        and pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) = pg_catalog.pg_get_expr(p.polqual, p.polrelid)
        and not exists (select 1 from pg_catalog.pg_policy o where o.polrelid = p.polrelid and o.oid <> p.oid)
        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
        and array(select distinct d.refobjid from pg_catalog.pg_depend d
              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
          = array(select f from unnest(array['public.levee_platform()'::regprocedure::oid, 'public.levee_scope()'::regprocedure::oid]) f order by 1);
    if v_policy is not null then
      select pg_catalog.quote_ident(a.attname), pg_catalog.format_type(a.atttypid, a.atttypmod) into v_column, v_type
        from pg_catalog.pg_attribute a
        where a.attrelid = v_relation and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d
            where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = v_policy and d.refclassid = 'pg_catalog.pg_class'::regclass
              and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1);
    end if;
    if v_column is not null and (select a.atttypid from pg_catalog.pg_attribute a where a.attrelid = v_relation and pg_catalog.quote_ident(a.attname) = v_column) in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
      -- The key compared with the owner's own text, byte for byte, as LeveeSchema.Keyed writes it.
      v_owner := case when v_type = 'text' then v_column else '(' || v_column || ')::text' end;
      foreach v_scope in array array['levee_scope()', $s$split_part(levee_scope(), ':'::text, 1)$s$] loop
        if v_using = '(levee_platform() OR (' || v_owner || $s$ = (NULLIF($s$ || v_scope || $s$, ''::text) COLLATE "C")))$s$ then
          return v_scope like '%split\_part(%';
        end if;
      end loop;
    end if;
    raise exception 'A connection''s OAuth grant is kept on a row its table isolates by scope or by partition, and %.% isn''t such a table',
      p_schema, p_table using errcode = 'LV004';
  end $$;
-- Where the row's grant is kept: the transaction's own scope, or its partition where the row's table is shared by every
-- subscope of one.
create or replace function public.levee_oauth_grant_home(p_scope text, p_schema text, p_table text, out home text, out partitioned boolean)
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_oauth_grant_scope(p_scope);
  begin
    partitioned := public.levee_oauth_grant_kind(p_schema, p_table);
    home := case when partitioned then split_part(v_scope, ':', 1) else v_scope end;
  end $$;
-- The grant's row, held until the transaction ends, made first where p_make: one kept under another home or kind (a
-- scope spelled another way) is refused, never a second grant. All null where there's none.
create or replace function public.levee_oauth_grant_held(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_make boolean)
  returns public.levee_oauth_grant language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare g public.levee_oauth_grant;
  begin
    if p_make then
      insert into public.levee_oauth_grant (scope, partitioned, provider, connection) values (p_home, p_partitioned, p_provider, p_connection)
        on conflict do nothing;
    end if;
    select * into g from public.levee_oauth_grant r where r.provider = p_provider and r.connection = p_connection for update;
    if found and (g.scope is distinct from p_home or g.partitioned is distinct from p_partitioned) then
      raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', p_home
        using errcode = 'LV005';
    end if;
    return g;
  end $$;
-- Whether the grant was retired: asked once its ledger row is held, in a statement of its own, so a removal that committed
-- while the row was waited on is seen; never from a snapshot taken before it, which wouldn't see it.
create or replace function public.levee_oauth_grant_gone(p_connection text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if current_setting('transaction_isolation') <> 'read committed' then
      raise exception 'A connection''s OAuth grant is asked of in a read committed transaction, not %', current_setting('transaction_isolation')
        using errcode = 'LV006';
    end if;
    return exists (select 1 from public.levee_oauth_grant_retired r where r.connection = p_connection);
  end $$;
-- A row removed, or given another grant (by any write, a trigger's included), retires the grant it named, in that write's
-- transaction: recorded whatever the provider, and every grant kept of it forgotten. Its arguments are the row's key
-- column and grant column, as the owner's HoldAggregates read them from the model.
create or replace function public.levee_oauth_grant_retire() returns trigger language plpgsql security definer
  set search_path = public, pg_temp
  as $$
  declare v_old jsonb := to_jsonb(old);
  declare v_new jsonb;
  declare v_connection text;
  begin
    if v_old ->> tg_argv[1] is null then
      return null;
    end if;
    if tg_op = 'UPDATE' then
      v_new := to_jsonb(new);
      if v_new ->> tg_argv[1] is not distinct from v_old ->> tg_argv[1] and v_new ->> tg_argv[0] is not distinct from v_old ->> tg_argv[0] then
        return null;
      end if;
    end if;
    -- The table the model maps, not the partition a partitioned one's row is in: the ledger keys a grant by the former.
    select format('%s.%s/%s/%s', n.nspname, c.relname, v_old ->> tg_argv[0], v_old ->> tg_argv[1]) into v_connection
      from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = coalesce(pg_catalog.pg_partition_root(tg_relid), tg_relid);
    insert into public.levee_oauth_grant_retired (connection, at) values (v_connection, clock_timestamp()) on conflict do nothing;
    update public.levee_oauth_grant r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
        access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
        updated_at = clock_timestamp()
      where r.connection = v_connection;
    return null;
  end $$;
-- The code recorded and a consent's turn taken, in one commit, with the home its tokens are sealed under: no turn when
-- the code was recorded before, in any scope.
create or replace function public.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_digest bytea)
  returns table (turn bigint, home text) language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare v_turn bigint;
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    insert into public.levee_oauth_code (provider, digest, scope, connection, at)
      values (p_provider, p_digest, v_home, v_connection, clock_timestamp())
      on conflict do nothing;
    if not found then
      return query select null::bigint, v_home;
      return;
    end if;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
    -- Retired: the code stays spent, and no turn is taken; no home tells it from a code delivered before.
    if public.levee_oauth_grant_gone(v_connection) then
      return query select null::bigint, null::text;
      return;
    end if;
    update public.levee_oauth_grant r set consent = r.consent + 1, pending = r.consent + 1, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection
      returning r.pending into v_turn;
    return query select v_turn, v_home;
  end $$;
-- A consent's tokens, kept as generation p_turn while that turn is the one pending; acknowledged, and not written again,
-- once it was. Any refresh claimed under the grant before is let go: its end writes nothing. An access token's end is
-- counted from the statement's arrival, before any wait on the row.
create or replace function public.levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint, p_access bytea, p_left interval, p_refresh bytea)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    if g.connection is null or public.levee_oauth_grant_gone(v_connection) then
      return false;
    end if;
    if g.pending is distinct from p_turn then
      return g.generation = p_turn;
    end if;
    update public.levee_oauth_grant r set generation = p_turn, pending = null, issuance = r.issuance + 1, state = 'connected',
        access_token = p_access, access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
        refresh_token = p_refresh, claim = null, claimed_until = null, ended_claim = null, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
    return true;
  end $$;
-- Whether the grant's token may be sent now, and what: the one decision every send's token is had by, every handoff of
-- one to the wire is checked by, and every refresh's end is written by, with the row held. A call holding a consent
-- (p_generation) is decided against it before anything else. Asked:
-- send: the call's token. Sent while it lives past p_skew (to its end where nothing renews it), and isn't the issuance
--   the vendor refused (p_refused); a refresh under way is waited out; otherwise a refresh is claimed, and committed,
--   before anything is exchanged; one nothing renews is retired.
-- hand: the token's consent still stands as it's handed to the wire, for a refresh form under its own live claim;
--   nothing written.
-- end: a claimed refresh's end, written once under its live claim; then what may be sent is the row's own token,
--   judged by its life alone, and nothing is claimed: a lapsed or displaced claim confers nothing of its own.
create or replace function public.levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_ask public.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome public.levee_oauth_refresh_outcome,
  p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval)
  returns table (verdict public.levee_oauth_verdict, home text, generation bigint, issuance bigint, claim uuid, access_token bytea,
    access_for interval, refresh_token bytea)
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare v_claim uuid := gen_random_uuid();
  declare v_now timestamptz;
  declare g public.levee_oauth_grant;
  begin
    if p_ask is null
        or (p_ask = 'send' and (p_claim is not null or p_outcome is not null or p_access is not null or p_left is not null or p_refresh is not null
          or p_lease is null or p_skew is null or (p_refused is not null and p_generation is null)))
        or (p_ask = 'hand' and (p_generation is null or p_refused is not null or p_outcome is not null or p_access is not null
          or p_left is not null or p_refresh is not null))
        or (p_ask = 'end' and (p_generation is null or p_claim is null or p_outcome is null or p_refused is not null
          or (p_outcome <> 'refreshed' and (p_access is not null or p_left is not null or p_refresh is not null)))) then
      raise exception 'A grant''s decision was asked %, with what that ask doesn''t take', coalesce(p_ask::text, 'nothing') using errcode = '22023';
    end if;
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    -- The store's clock once the row is held: a wait on its lock is no token's life.
    v_now := clock_timestamp();
    if public.levee_oauth_grant_gone(v_connection) then
      return query select (case when p_generation is null then 'required' else 'superseded' end)::public.levee_oauth_verdict,
        v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if p_generation is not null and (g.connection is null or g.generation <> p_generation) then
      return query select 'superseded'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.connection is null then
      return query select 'required'::public.levee_oauth_verdict, v_home, null::bigint, null::bigint, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.state = 'refreshing' and g.claimed_until <= v_now then
      -- Its refresh token may have reached the vendor: forgotten, never handed out again.
      update public.levee_oauth_grant r set state = 'spent', access_token = null, access_until = null, refresh_token = null,
          claim = null, claimed_until = null, updated_at = v_now
        where r.provider = p_provider and r.connection = v_connection
        returning r.* into g;
    end if;
    if p_ask = 'hand' then
      return query select (case
          when g.state in ('none', 'spent') then 'required'
          when p_claim is not null and (g.state <> 'refreshing' or g.claim is distinct from p_claim) then 'required'
          else 'send' end)::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if p_ask = 'end' then
      if g.ended_claim is distinct from p_claim and g.claim = p_claim and g.state = 'refreshing' then
        update public.levee_oauth_grant r set
            state = case p_outcome when 'spent' then 'spent' else 'connected' end,
            issuance = case p_outcome when 'refreshed' then r.issuance + 1 else r.issuance end,
            access_token = case p_outcome when 'refreshed' then p_access when 'spent' then null else r.access_token end,
            access_until = case p_outcome
              when 'refreshed' then case when p_access is not null and p_left is not null then statement_timestamp() + p_left end
              when 'spent' then null else r.access_until end,
            refresh_token = case p_outcome when 'refreshed' then coalesce(p_refresh, r.refresh_token) when 'spent' then null else r.refresh_token end,
            claim = null, claimed_until = null, ended_claim = p_claim, updated_at = v_now
          where r.provider = p_provider and r.connection = v_connection
          returning r.* into g;
      end if;
      return query select (case
          when p_outcome = 'spent' or g.state in ('none', 'spent') then 'required'
          when p_outcome = 'unsent' or g.state <> 'connected' or g.access_token is null or g.access_until <= v_now then 'released'
          else 'send' end)::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid,
        case when p_outcome = 'refreshed' and g.state = 'connected' and (g.access_until is null or g.access_until > v_now) then g.access_token end,
        case when p_outcome = 'refreshed' and g.state = 'connected' then g.access_until - v_now end, null::bytea;
      return;
    end if;
    if g.state in ('none', 'spent') then
      return query select 'required'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.state = 'refreshing' then
      return query select 'wait'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.access_token is not null and (p_refused is null or g.issuance <> p_refused)
        and (g.access_until is null or g.access_until - v_now > case when g.refresh_token is null then interval '0' else p_skew end) then
      return query select 'send'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, g.access_token,
        g.access_until - v_now, null::bytea;
      return;
    end if;
    if g.refresh_token is not null then
      update public.levee_oauth_grant r set state = 'refreshing', claim = v_claim, claimed_until = v_now + p_lease, ended_claim = null, updated_at = v_now
        where r.provider = p_provider and r.connection = v_connection;
      return query select 'claimed'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, v_claim, null::bytea, null::interval, g.refresh_token;
      return;
    end if;
    -- Nothing renews it, and it's ended or refused: retired on every node, and only a new consent connects it.
    update public.levee_oauth_grant r set state = 'spent', access_token = null, access_until = null, updated_at = v_now
      where r.provider = p_provider and r.connection = v_connection;
    return query select 'required'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
  end $$;
-- The grant forgotten at a generation of its own, in the caller's transaction: a consent under way, and any claim, fenced
-- for every scope the row is kept for.
create or replace function public.levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
    -- Retired stays retired: a disconnect never makes a grant its row no longer names consentable again.
    if public.levee_oauth_grant_gone(v_connection) then
      return;
    end if;
    update public.levee_oauth_grant r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
        access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
        updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
  end $$;
revoke all on function public.levee_oauth_grant_scope(text) from public;
revoke all on function public.levee_oauth_grant_kind(text, text) from public;
revoke all on function public.levee_oauth_grant_home(text, text, text) from public;
revoke all on function public.levee_oauth_grant_held(text, boolean, text, text, boolean) from public;
revoke all on function public.levee_oauth_grant_gone(text) from public;
revoke all on function public.levee_oauth_grant_retire() from public;
revoke all on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval) from public;
revoke all on function public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea) from public;
revoke all on function public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea) from public;
revoke all on function public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval), public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea), public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea), public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) to %I', public.levee_runtime());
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
-- Whether its caller was a member (0.8.0), so a discard settled later is restored as one.
alter table public.levee_job_end add column if not exists member boolean not null default false;
-- The access words its caller's credential limited it to (0.8.0), so a discard settled later is held to them.
alter table public.levee_job_end add column if not exists access jsonb;
-- Whether its caller was a guest (0.8.0), so a discard settled later is held to the guest's own partition.
alter table public.levee_job_end add column if not exists guest boolean not null default false;
-- The binding of the vendor's delivery that enqueued it (0.11.0), so a discard settled later is held where the delivery was.
alter table public.levee_job_end add column if not exists bound jsonb;
-- No policy and no grant: the runtime role reaches it through the functions below alone; their owner reads it whole.
alter table public.levee_job_end enable row level security;
revoke all on table public.levee_job_end from public;
alter table public.levee_billed_send add column if not exists job_table regclass;
alter table public.levee_billed_send add column if not exists job_id bigint;
create index if not exists levee_billed_send_job on public.levee_billed_send (job_table, job_id) where job_id is not null;
create table if not exists public.levee_job_reached (
  job_table regclass not null,
  job_id bigint not null,
  at timestamptz not null default clock_timestamp(),
  primary key (job_table, job_id)
);
alter table public.levee_job_reached enable row level security;
revoke all on table public.levee_job_reached from public;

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
-- Whether a billed send of the job's may have reached its vendor (one with no outcome, or handed to the wire, its
-- credential not refused), or an effect it did once may have acted (landed, or pending once handed over).
create or replace function public.levee_job_end_reached_of(p_jobs regclass, p_job bigint) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select coalesce((select bool_or(b.outcome is null or (b.may_have_reached and b.failure is distinct from 'provider.credential_refused'))
        from public.levee_billed_send b where b.job_table = p_jobs and b.job_id = p_job), false)
        or exists (select 1 from public.levee_once o where o.job_table = p_jobs and o.job_id = p_job
          and (o.state = 'landed' or (o.state = 'pending' and o.handed_at is not null)))
        or exists (select 1 from public.levee_job_reached r where r.job_table = p_jobs and r.job_id = p_job) $$;
-- An unbilled send that changes a vendor (keyed, idempotent) handed to the wire by the job's attempt, committed before it
-- leaves, beside the run's own transaction: in Levee's bookkeeping, held to the attempt and its caller (0.9.0).
create or replace function public.levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
    insert into public.levee_job_reached (job_table, job_id) values (p_jobs, p_job) on conflict do nothing;
  end $$;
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
      error_kind, attempts, may_have_reached, discard, discard_input, sealed, member, access, guest, bound)
      values (p_jobs, p_job, 'pending_discard', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', p_caller_scope, p_credential, p_ended, p_code, p_kind, p_attempts, v_reached,
        p_discard, p_input, p_sealed, coalesce(current_setting('levee.membered', true), '') = 'on',
        nullif(coalesce(current_setting('levee.access', true), ''), '')::jsonb, coalesce(current_setting('levee.guest', true), '') = 'on',
        nullif(coalesce(current_setting('levee.job_bound', true), ''), '')::jsonb)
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
    -- A mark is read as long as the job may run or end: kept until its row is gone and no end of it waits to be sent.
    execute format('delete from public.levee_job_reached r where r.job_table = $1 '
      || 'and not exists (select 1 from %s j where j.id = r.job_id) '
      || 'and not exists (select 1 from public.levee_job_end e where e.job_table = r.job_table and e.job_id = r.job_id and e.state = ''pending_discard'')',
      p_jobs) using p_jobs;
  end $$;
-- A billed send made in a job's run, naming the job; alpha.6.5's writer beside it, for an instance that names none, and
-- 0.9.0's, for one that names no endpoint's origin.
create or replace function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint)
  returns uuid language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_id uuid := public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin);
  begin
    update public.levee_billed_send set job_table = p_job_table, job_id = p_job where id = v_id;
    return v_id;
  end $$;
drop function if exists public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint);
create function public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
  p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint)
  returns uuid language sql
  as $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null, p_job_table, p_job) $$;
revoke all on function public.levee_job_end_hold_of(regclass) from public;
revoke all on function public.levee_job_end_hold(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_caller(public.levee_job_end) from public;
revoke all on function public.levee_job_end_guard(text) from public;
revoke all on function public.levee_job_end_succeed(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_held(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_reached_of(regclass, bigint) from public;
revoke all on function public.levee_job_end_reached(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_reach(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text) from public;
revoke all on function public.levee_job_end_find(regclass, bigint) from public;
revoke all on function public.levee_job_end_take(regclass, bigint) from public;
revoke all on function public.levee_job_end_delivered(regclass, bigint) from public;
revoke all on function public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer) from public;
revoke all on function public.levee_job_end_stranded(regclass) from public;
revoke all on function public.levee_job_end_sweep(regclass) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) from public;
revoke all on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_job_end_hold(regclass, bigint, timestamptz), public.levee_job_end_succeed(regclass, bigint, timestamptz), public.levee_job_end_reached(regclass, bigint, timestamptz), public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text), public.levee_job_end_find(regclass, bigint), public.levee_job_end_take(regclass, bigint), public.levee_job_end_delivered(regclass, bigint), public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer), public.levee_job_end_stranded(regclass), public.levee_job_end_sweep(regclass), public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint), public.levee_job_end_reach(regclass, bigint, timestamptz), public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) to %I', public.levee_runtime());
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
-- The way each came in (0.9.0): a webhook's, or a poll's or a held socket's (0.11.0), whose processing needs its root
-- and where but no key. 0.9.0's check, found by its exact definition whatever it's named, gives way to one with the socket.
alter table public.levee_inbound add column if not exists via text not null default 'webhook';
do $levee$
declare r record;
declare v_quote text := current_setting('quote_all_identifiers');
begin
  -- Deparsed as the definition was printed: quoting every identifier would miss it.
  perform set_config('quote_all_identifiers', 'off', true);
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK ((via = ANY (ARRAY[''webhook''::text, ''poll''::text])))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  perform set_config('quote_all_identifiers', v_quote, true);
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_via') then
    alter table public.levee_inbound add constraint levee_inbound_via check (via in ('webhook', 'poll', 'socket'));
  end if;
end $levee$;
-- How many times a later copy took the place of the delivery after its record didn't read (0.9.0).
alter table public.levee_inbound add column if not exists reopened integer not null default 0;
-- The partition it's bound to, any of its scopes (0.10.0): a root its table isolates by partition. Bound so, it's
-- bound to nothing else; one kept before is bound to its partition's own key, and stays so.
alter table public.levee_inbound add column if not exists bound_partition text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_partition') then
    alter table public.levee_inbound add constraint levee_inbound_partition
      check (bound_partition is null or (bound_scope is null and bound_parent is null));
  end if;
end $levee$;
-- The one partition a platform's delivery was handed to (0.10.0), recorded once by its hook's handoff: every attempt
-- after, and a replay, writes there or nowhere. Only a platform's delivery is handed one.
alter table public.levee_inbound add column if not exists handed_to text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_handed') then
    alter table public.levee_inbound add constraint levee_inbound_handed
      check (handed_to is null or (bound_scope is null and bound_parent is null and bound_partition is null));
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
-- Each polled connection's cursor (0.9.0), by its source and its owner's namespace, so a root reassigned starts fresh: where
-- its last page ended, the lease a poll holds it by, and how long it backs off after a refusal.
create table if not exists public.levee_inbound_cursor (
  source text not null,
  namespace text not null,
  connection text not null,
  cursor text,
  claim uuid,
  claimed_until timestamptz,
  failures integer not null default 0,
  next_at timestamptz,
  at timestamptz not null default clock_timestamp(),
  child text not null default '',
  primary key (source, namespace, child)
);
-- A cursor per child of a connection (0.12.0), empty for the connection polled whole: a cursor kept before is the
-- connection's whole, and its key gains the child.
alter table public.levee_inbound_cursor add column if not exists child text not null default '';
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c where c.conrelid = 'public.levee_inbound_cursor'::regclass and c.contype = 'p'
      and cardinality(c.conkey) = 2 loop
    execute format('alter table public.levee_inbound_cursor drop constraint %I', r.conname);
    alter table public.levee_inbound_cursor add primary key (source, namespace, child);
  end loop;
end $levee$;
-- Each held socket's claim (0.11.0), by its source and its owner's namespace: the token its holder accepts under, until
-- when, and the cursor its envelopes committed. Apart from a poll's: a source held open may be polled as a backstop.
create table if not exists public.levee_inbound_socket (
  source text not null,
  namespace text not null,
  connection text not null,
  claim uuid,
  claimed_until timestamptz,
  taken_at timestamptz,
  held_until timestamptz,
  cursor text,
  at timestamptz not null default clock_timestamp(),
  primary key (source, namespace)
);
-- The end of its holder's term, past which no lease is kept live: added for an install of its first shape, whose live
-- claim then ends at its lease, its cursor kept for the next holder.
alter table public.levee_inbound_socket add column if not exists held_until timestamptz;
update public.levee_inbound_socket set held_until = claimed_until where held_until is null and claim is not null;
-- Each transaction a platform's delivery wrote in at the platform's level (0.10.0), kept as long as the delivery, so it's
-- never handed to a partition after. One kept before 0.10.0 left no such trace (a replay resets its attempts, not its
-- committed steps), so every one is taken to have written so.
do $levee$
begin
  if to_regclass('public.levee_inbound_platform_write') is null then
    create table public.levee_inbound_platform_write (
      receipt uuid not null references public.levee_inbound (id) on delete cascade,
      tx bigint not null,
      primary key (receipt, tx)
    );
    insert into public.levee_inbound_platform_write (receipt, tx)
      select i.id, 0 from public.levee_inbound i
        where i.bound_scope is null and i.bound_parent is null and i.bound_partition is null;
  end if;
end $levee$;
-- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
alter table public.levee_inbound_platform_write enable row level security;
revoke all on table public.levee_inbound_platform_write from public;
alter table public.levee_inbound enable row level security;
alter table public.levee_inbound_decision enable row level security;
alter table public.levee_inbound_cursor enable row level security;
alter table public.levee_inbound_socket enable row level security;
revoke all on table public.levee_inbound from public;
revoke all on table public.levee_inbound_decision from public;
revoke all on table public.levee_inbound_cursor from public;
revoke all on table public.levee_inbound_socket from public;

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
-- A delivery kept with its processing job in this transaction, a webhook's or a poll's alike; a duplicate (the same
-- key in the same namespace, whichever way either came) keeps nothing new but when it was last received, and is
-- answered as the delivery it repeats. A vendor-named delivery rejected because its record didn't read ran no hook,
-- so a later copy, verified as it arrived, takes its place and is processed afresh (0.9.0): what kept the first from
-- reading (the app's mapping, fixed since) needn't lose the event. Its row's lock decides which copy reopens it.
drop function if exists public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer, text);
create or replace function public.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
  p_via text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    insert into public.levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent,
      bound_partition, payload, max_attempts, via)
      values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_partition, p_payload, p_max_attempts, p_via)
      on conflict (source, namespace, key_kind, event_key) do nothing
      returning id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', false);
    end if;
    update public.levee_inbound i set payload = p_payload, via = p_via, connection = p_connection, subject = p_subject,
        bound_scope = p_scope, bound_parent = p_parent, bound_partition = p_partition, state = 'pending', attempts = 0, max_attempts = p_max_attempts, code = null,
        reason = null, settled_at = null, last_attempted_at = null, last_received_at = clock_timestamp(),
        reopened = i.reopened + 1
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
        and i.key_kind = 'vendor' and i.state = 'rejected'
        -- One that was handed to a partition, or wrote at the platform's level, is taken over only by a copy for the
        -- same system, bound to the platform still: any other is its duplicate, the record of where it wrote kept.
        and ((i.handed_to is null and not exists (select 1 from public.levee_inbound_platform_write w where w.receipt = i.id))
          or (p_scope is null and p_parent is null and p_partition is null and i.subject = p_subject))
      returning i.id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', true);
    end if;
    update public.levee_inbound i set last_received_at = clock_timestamp()
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
      returning i.id into v_id;
    -- Swept between the insert and here: kept as new after all.
    if v_id is null then
      return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
        p_partition, p_payload, p_queue, p_max_attempts, p_via);
    end if;
    return jsonb_build_object('id', v_id, 'duplicate', true, 'reopened', false);
  end $$;
-- A webhook's verified delivery.
drop function if exists public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer);
create or replace function public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'webhook');
  end $$;
-- A source's cursors, each its row's version, read in the snapshot its roots are listed in, for its fan-out's sweep.
create or replace function public.levee_inbound_poll_cursors(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'child', c.child, 'version', c.xmin::text)
      from public.levee_inbound_cursor c where c.source = p_source order by c.namespace, c.child;
  end $$;
-- A source's targets due a poll, of those its roots and their children name now (each namespace and child, empty for the
-- connection whole, with its connection and its root's name): a cursor nothing named in that snapshot (gone, left out by
-- where, reassigned, aged out), p_dead, is swept unless it changed since, so a fan-out that listed before a target was
-- made never sweeps the cursor a later one's poll made (0.11.0); one leased or backing off isn't due; each due is given
-- a poll job naming its root, namespace and child (0.12.0), inserted as the owner, unless one for the same target is
-- still to run, or running and started within p_stale (its lease): one older holds nothing, its node dead until Oxbow
-- rescues it. One fan-out of a source at a time, so two never both find a target with none. Levee's own, as the platform.
drop function if exists public.levee_inbound_poll_due(regclass, text, text, text[], text[]);
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
  p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
  returns setof jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_poll_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_poll_connection'), hashtext(p_source));
    delete from public.levee_inbound_cursor c using unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
      where c.source = p_source and c.namespace = d.namespace and c.child = d.child and c.xmin::text = d.version
        and not exists (select 1 from unnest(p_namespaces, p_children) as n(namespace, child)
          where n.namespace = c.namespace and n.child = c.child);
    for r in select n.namespace, n.child, n.connection, n.root from unnest(p_namespaces, p_children, p_connections, p_roots) as n(namespace, child, connection, root)
        where not exists (select 1 from public.levee_inbound_cursor c where c.source = p_source and c.namespace = n.namespace
          and c.child = n.child and (c.claimed_until > clock_timestamp() or c.next_at > clock_timestamp()))
        order by n.namespace, n.child loop
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''root'', '''') = $5 and coalesce(args ->> ''child'', '''') = $6 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $4)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_poll_connection', p_source, r.connection, p_stale, r.root, r.child;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_poll_connection', jsonb_strip_nulls(jsonb_build_object('source', p_source, 'connection', r.connection,
            'root', nullif(r.root, ''), 'namespace', r.namespace, 'child', nullif(r.child, ''))), p_queue;
      end if;
      return next jsonb_build_object('namespace', r.namespace, 'child', r.child);
    end loop;
  end $$;
-- 0.11.0's fan-out, kept for a Host of 0.11.0 through a rolling upgrade: its connections each polled whole.
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_stale interval)
  returns setof text language sql security definer set search_path = public, pg_temp
  as $$
    select d ->> 'namespace' from public.levee_inbound_poll_due(p_jobs, p_source, p_queue, p_namespaces,
      array_fill(''::text, array[cardinality(p_namespaces)]), p_connections, array_fill(''::text, array[cardinality(p_namespaces)]),
      p_dead, array_fill(''::text, array[cardinality(p_dead)]), p_dead_versions, p_stale) d
  $$;
-- A connection's lease, taken in a short transaction of its own, unless another poll holds it or it's backing off: its
-- row made as it's first polled, then skipped while another transaction holds it.
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    insert into public.levee_inbound_cursor (source, namespace, child, connection) values (p_source, p_namespace, p_child, p_connection)
      on conflict do nothing;
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update skip locked;
    if not found or r.claimed_until > clock_timestamp() or r.next_at > clock_timestamp() then
      return null;
    end if;
    update public.levee_inbound_cursor c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) returns jsonb
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_claim(p_source, p_namespace, '', p_connection, p_lease) $$;
-- The cursor a claim still holds, live, as its poll started from, locked to the end of the transaction; null when it
-- isn't (lost, lapsed, or advanced by another).
drop function if exists public.levee_inbound_poll_held(text, text, uuid, text);
create or replace function public.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text)
  returns public.levee_inbound_cursor language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update;
    if not found or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() or r.cursor is distinct from p_from then
      return null;
    end if;
    return r;
  end $$;
-- The page a claim read, each event kept as a webhook's delivery is, and the cursor advanced to p_next by compare and
-- set, in this transaction, which also holds the root: all of it, or nothing kept and the cursor where it was.
drop function if exists public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, integer);
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
  p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare e jsonb;
  declare v_kept jsonb;
  declare v_accepted integer := 0;
  declare v_duplicates integer := 0;
  declare v_reopened jsonb := '[]';
  begin
    perform public.levee_inbound_poll_guard();
    if (public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from)).source is null then
      return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', v_reopened);
    end if;
    for e in select * from jsonb_array_elements(p_events) loop
      v_kept := public.levee_inbound_keep(p_jobs, (e ->> 'id')::uuid, p_source, p_namespace, e ->> 'kind', e ->> 'key', p_connection, p_subject,
        p_scope, p_parent, p_partition, e ->> 'payload', p_queue, p_max_attempts, 'poll');
      if (v_kept ->> 'duplicate')::boolean then
        v_duplicates := v_duplicates + 1;
      else
        v_accepted := v_accepted + 1;
      end if;
      if (v_kept ->> 'reopened')::boolean then
        v_reopened := v_reopened || to_jsonb(e ->> 'key');
      end if;
    end loop;
    update public.levee_inbound_cursor c set cursor = p_next, claim = null, claimed_until = null, failures = 0,
        next_at = clock_timestamp() + p_wait, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
    return jsonb_build_object('held', true, 'accepted', v_accepted, 'duplicates', v_duplicates, 'reopened', v_reopened);
  end $$;
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, '', p_claim, p_from, p_next, null, p_events, p_connection, p_subject,
    p_scope, p_parent, p_partition, p_queue, p_max_attempts) $$;
-- A refused poll's connection backed off, fenced as an accept is: twice as long after each refusal in a row, from
-- p_every to an hour (or p_every, if longer).
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    r := public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
    if r.source is null then
      return false;
    end if;
    update public.levee_inbound_cursor c set claim = null, claimed_until = null, failures = c.failures + 1,
        next_at = clock_timestamp() + least(p_every * power(2, least(c.failures + 1, 16)), greatest(p_every, interval '1 hour')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child;
    return true;
  end $$;
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval)
  returns boolean language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_refused(p_source, p_namespace, '', p_claim, p_from, p_every) $$;
-- A poll that ended with no page (a failure that may pass): its claim released, so the next fan-out takes it.
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    update public.levee_inbound_cursor c set claim = null, claimed_until = null
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
  end $$;
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) returns void
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_release(p_source, p_namespace, '', p_claim) $$;
-- A poll's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_poll_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s polls are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A held socket's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_socket_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s held sockets are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A connection's socket claimed by its next holder, in the transaction that holds its root: when no one holds it (none
-- yet, released, or lapsed), or when the claim held is p_over, the one its successor was started to take over. It
-- waits on an accept in flight, so all that commits under a claim commits before the next is taken. Its term, p_term,
-- runs from once the row is held: no lease, this one or a renewal, is live past it.
drop function if exists public.levee_inbound_socket_take(text, text, text, uuid, interval);
create or replace function public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval,
  p_term interval)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if p_term is null or not isfinite(p_term) or p_term <= interval '0' then
      raise exception 'A held socket''s claim is taken for a term' using errcode = '22023';
    end if;
    insert into public.levee_inbound_socket (source, namespace, connection) values (p_source, p_namespace, p_connection) on conflict do nothing;
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if r.claim is not null and r.claimed_until > clock_timestamp() and r.claim is distinct from p_over then
      return null;
    end if;
    v_until := clock_timestamp() + p_term;
    update public.levee_inbound_socket c set connection = p_connection, claim = gen_random_uuid(),
        claimed_until = least(clock_timestamp() + p_lease, v_until), taken_at = clock_timestamp(), held_until = v_until,
        at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
-- The connection's row, locked to the end of the transaction, while p_claim is the one held and live; null when it
-- isn't. Judged once the lock is held, on the clock then: a wait behind a lock that changed nothing re-reads no row.
create or replace function public.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid)
  returns public.levee_inbound_socket language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if not found or r.claim is null or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() then
      return null;
    end if;
    return r;
  end $$;
-- A holder's claim kept live another p_lease, while it's still the one held and live: null once it isn't.
create or replace function public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval)
  returns timestamptz language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if (public.levee_inbound_socket_held(p_source, p_namespace, p_claim)).source is null then
      return null;
    end if;
    -- Capped once the row is held, on the clock then: a renewal that waited on it extends nothing past the term.
    update public.levee_inbound_socket c set claimed_until = least(clock_timestamp() + p_lease, coalesce(c.held_until, 'infinity')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace
      returning c.claimed_until into v_until;
    return v_until;
  end $$;
-- An envelope the socket brought, kept as a webhook's delivery is, under the vendor's id for it, in this transaction,
-- which also holds the root: only while p_claim is the one held, live, for this connection, and, when it carries a
-- cursor, the cursor its holder last committed is the one kept; held false otherwise, before its key is looked at, so
-- a superseded holder is answered nothing it could acknowledge, its duplicate included.
create or replace function public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_kept jsonb;
  begin
    perform public.levee_inbound_socket_guard();
    if coalesce(p_key, '') = '' then
      raise exception 'A socket''s envelope is named by the vendor''s id for it' using errcode = '22023';
    end if;
    r := public.levee_inbound_socket_held(p_source, p_namespace, p_claim);
    if r.source is null or r.connection is distinct from p_connection or (p_next is not null and r.cursor is distinct from p_from) then
      return jsonb_build_object('held', false);
    end if;
    v_kept := public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, 'vendor', p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'socket');
    if p_next is not null then
      update public.levee_inbound_socket c set cursor = p_next, at = clock_timestamp() where c.source = p_source and c.namespace = p_namespace;
    end if;
    return v_kept || jsonb_build_object('held', true);
  end $$;
-- A holder's end with no successor: its claim given up, so the next take needn't wait for it to lapse.
create or replace function public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    update public.levee_inbound_socket c set claim = null, claimed_until = null, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.claim = p_claim;
  end $$;
-- A holder's claim held for share to the end of this transaction while it's the one held and live: what its credential
-- is read under, in the connection's own transaction, so a holder superseded or lapsed opens nothing.
create or replace function public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for share;
    if not found or not coalesce(r.claim = p_claim and r.claimed_until > clock_timestamp(), false) then
      raise exception 'The held socket''s claim % is no longer the one held', p_claim using errcode = 'LVJ01';
    end if;
  end $$;
-- A source's held sockets due a holder, of the connections its roots name now (each namespace with its connection),
-- one supervisor of a source at a time. A row is swept only as one its listing saw no root name (p_dead, each at the
-- row version p_dead_versions it saw), unchanged since, once its claim is gone or lapsed: a live holder on a root gone is ended by its own renewal,
-- which holds the root. Each named one with no claim, a lapsed one, or one whose term ends within p_lead is given a
-- holder over that claim (null for none), inserted as the owner, unless one is still to run: a running one counts only
-- for p_stale after its attempt began, since a holder takes its claim first, so one that hasn't by then is dead.
create or replace function public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval)
  returns setof text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_socket_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_socket_hold'), hashtext(p_source));
    delete from public.levee_inbound_socket c using unnest(p_dead, p_dead_versions) as d(namespace, version)
      where c.source = p_source and c.namespace = d.namespace and c.xmin::text = d.version and not (c.namespace = any(p_namespaces))
        and (c.claim is null or c.claimed_until <= clock_timestamp());
    for r in select n.namespace, n.connection, c.claim, c.claimed_until, c.held_until
        from unnest(p_namespaces, p_connections) as n(namespace, connection)
        left join public.levee_inbound_socket c on c.source = p_source and c.namespace = n.namespace
        order by n.namespace loop
      continue when r.claim is not null and r.claimed_until > clock_timestamp() and r.held_until - p_lead > clock_timestamp();
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''over'', '''') = $4 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $5)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_socket_hold', p_source, r.connection, coalesce(r.claim::text, ''), p_stale;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_socket_hold', jsonb_build_object('source', p_source, 'connection', r.connection, 'over', r.claim), p_queue;
      end if;
      return next r.namespace;
    end loop;
  end $$;
-- A source's held sockets, each its claim, when it was taken and until when, for whatever starts their holders.
create or replace function public.levee_inbound_socket_holders(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'connection', c.connection, 'claim', c.claim, 'taken_at', c.taken_at,
        'claimed_until', c.claimed_until, 'version', c.xmin::text)
      from public.levee_inbound_socket c where c.source = p_source order by c.namespace;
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
-- delivery was accepted under: its subject, and its scope, a scope of its partition, a partition of its parent, or,
-- bound to the platform, as the system, no tenant's scope and no parent's level until it's handed to a partition,
-- and a scope of that partition after. A platform's write at no tenant's level holds the delivery's row for share
-- until it commits, so no handoff passes it, and leaves its mark, its transaction's own, so none follows it.
create or replace function public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_platform boolean;
  begin
    select * into r from public.levee_inbound i where i.id = p_receipt;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    v_platform := r.bound_scope is null and r.bound_parent is null and r.bound_partition is null;
    if v_platform and public.levee_scope() = '' then
      select * into r from public.levee_inbound i where i.id = p_receipt for share;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.subject is distinct from current_setting('levee.subject', true)
       or (r.bound_scope is not null and r.bound_scope is distinct from public.levee_scope())
       or (r.bound_parent is not null and r.bound_parent is distinct from public.levee_parent())
       or (r.bound_partition is not null
           and (public.levee_scope() = '' or split_part(public.levee_scope(), ':', 1) <> r.bound_partition))
       or (v_platform and current_setting('levee.system', true) is distinct from 'on')
       or (v_platform and public.levee_scope() = '' and (public.levee_parent() is not null or r.handed_to is not null))
       or (v_platform and public.levee_scope() <> ''
           and (r.handed_to is null or public.levee_platform()
                or split_part(public.levee_scope(), ':', 1) <> r.handed_to)) then
      raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
    end if;
    if v_platform and public.levee_scope() = '' then
      insert into public.levee_inbound_platform_write (receipt, tx) values (r.id, txid_current()) on conflict do nothing;
    end if;
  end $$;
-- A platform's delivery handed to one partition by its job's running attempt, the first time: answered what's
-- recorded, the partition, or '' where it wrote at the platform's level already. Its row held for update, so a
-- platform write in flight commits first.
create or replace function public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz, p_partition text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if coalesce(p_partition, '') = '' or strpos(p_partition, ':') > 0 then
      raise exception 'A delivery is handed a partition, not %', coalesce(p_partition, 'null') using errcode = '22023';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt for update;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.bound_scope is not null or r.bound_parent is not null or r.bound_partition is not null then
      raise exception 'Delivery % isn''t the platform''s: only a platform''s delivery is handed a partition', p_receipt using errcode = '42501';
    end if;
    if r.handed_to is not null then
      return r.handed_to;
    end if;
    if exists (select 1 from public.levee_inbound_platform_write w where w.receipt = r.id) then
      return '';
    end if;
    update public.levee_inbound i set handed_to = p_partition where i.id = r.id;
    return p_partition;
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
-- Whether the transaction may see a delivery: the platform; the delivery's scope, or a scope of its partition; or, at
-- its parent's level, its parent's.
create or replace function public.levee_inbound_visible(r public.levee_inbound) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select public.levee_platform()
           or (r.bound_scope is not null and r.bound_scope = public.levee_scope())
           or (r.bound_partition is not null and public.levee_scope() <> ''
               and r.bound_partition = split_part(public.levee_scope(), ':', 1))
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
-- decided kept, so it resumes where it was. Only in its own scope or a scope of its partition, or by the platform (a
-- parent's delivery, since a parent's level writes nothing); its queue the source's, from p_queues.
create or replace function public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
    select * into r from public.levee_inbound i
      where i.id = p_receipt and (public.levee_platform() or (i.bound_scope is not null and i.bound_scope = public.levee_scope())
        or (i.bound_partition is not null and public.levee_scope() <> ''
            and i.bound_partition = split_part(public.levee_scope(), ':', 1)))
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
revoke all on function public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text) from public;
revoke all on function public.levee_inbound_poll_held(text, text, text, uuid, text) from public;
revoke all on function public.levee_inbound_poll_guard() from public;
revoke all on function public.levee_inbound_socket_guard() from public;
revoke all on function public.levee_inbound_socket_held(text, text, uuid) from public;
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
revoke all on function public.levee_inbound_decision(uuid, text) from public;
revoke all on function public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text) from public;
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_cursors(text) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, text, uuid) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval) from public;
revoke all on function public.levee_inbound_socket_renew(text, text, uuid, interval) from public;
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_socket_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_holders(text) from public;
revoke all on function public.levee_inbound_socket_fence(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer), public.levee_inbound_hold(uuid, regclass, bigint, timestamptz), public.levee_inbound_load(regclass, bigint, timestamptz), public.levee_inbound_decide(uuid, text, text), public.levee_inbound_decision(uuid, text), public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text), public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text), public.levee_inbound_stranded(regclass, text), public.levee_inbound_requeue(uuid, regclass, text), public.levee_inbound_sweep(text, interval, interval), public.levee_inbound_list(text, timestamptz, integer), public.levee_inbound_replay(uuid, regclass, jsonb), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval), public.levee_inbound_poll_cursors(text), public.levee_inbound_poll_claim(text, text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, text, uuid), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval), public.levee_inbound_poll_claim(text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, uuid), public.levee_inbound_socket_take(text, text, text, uuid, interval, interval), public.levee_inbound_socket_renew(text, text, uuid, interval), public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer), public.levee_inbound_socket_release(text, text, uuid), public.levee_inbound_socket_holders(text), public.levee_inbound_socket_fence(text, text, uuid), public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_api_key (
  id uuid primary key,
  prefix text not null unique check (prefix <> ''),
  hash bytea not null check (octet_length(hash) = 32),
  scope_key text not null check (scope_key <> ''),
  access text[] not null check (cardinality(access) > 0),
  issued_by text not null check (issued_by <> ''),
  issued_at timestamptz not null default now(),
  expires_at timestamptz,
  revoked_at timestamptz,
  last_used_at timestamptz
);
create index if not exists levee_api_key_scope on public.levee_api_key (scope_key);
-- 0.15.0: the lead a key was issued under, which it's read under alone. Made with the column: a row from before was issued
-- under 0.14.0's, lvk_.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_api_key'::regclass
      and a.attname = 'lead' and not a.attisdropped) then
    alter table public.levee_api_key add column lead text;
    update public.levee_api_key set lead = 'lvk_';
    alter table public.levee_api_key alter column lead set not null;
    alter table public.levee_api_key add constraint levee_api_key_lead check (lead ~ '^[a-z][a-z0-9_]{1,14}_$');
  end if;
end $levee$;
-- 0.14.0's, which read a key by its public id whatever lead it was presented under.
drop function if exists public.levee_api_key_issue(uuid, text, bytea, text[], timestamptz);
drop function if exists public.levee_api_key_resolve(text);
revoke all on table public.levee_api_key from public;
-- The scope a key is issued or revoked in: a write in one scope key, never the platform's across every scope.
create or replace function public.levee_api_key_scope() returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An API key is issued and revoked in a scope''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'An API key is issued and revoked in a write' using errcode = '25006';
    end if;
    return public.levee_scope();
  end $$;
create or replace function public.levee_api_key_issue(p_id uuid, p_lead text, p_prefix text, p_hash bytea, p_access text[], p_expires timestamptz)
  returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_api_key_scope();
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' then
      raise exception 'An API key is issued by a caller' using errcode = '42501';
    end if;
    -- Under the app's issued lead alone, held until this commits so the owner's change of the leads waits for it.
    perform from public.levee_credential_lead l where l.kind = 'api_key' and l.issued and l.lead = p_lead for share;
    if not found then
      raise exception 'An API key is issued under the lead the app issues keys under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by, expires_at)
      values (p_id, p_lead, p_prefix, p_hash, v_scope, p_access, v_subject, p_expires);
  end $$;
-- A key of the transaction's scope revoked: false when it isn't one, or was revoked already.
create or replace function public.levee_api_key_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_api_key_scope();
  begin
    update public.levee_api_key k set revoked_at = now() where k.id = p_id and k.scope_key = v_scope and k.revoked_at is null;
    return found;
  end $$;
-- The transaction's scope's keys, never their hash.
create or replace function public.levee_api_key_list()
  returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
    revoked_at timestamptz, last_used_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at
        from public.levee_api_key k
        where not public.levee_platform() and public.levee_scope() <> '' and k.scope_key = public.levee_scope()
        order by k.issued_at, k.id $$;
-- Whether the transaction is Levee's own key unit: the platform's, as the system subject that resolves keys.
create or replace function public.levee_api_key_resolver() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.keys' $$;
-- A live key by its public id, presented under the lead it was issued under: nothing for one revoked, expired, unknown or
-- under another lead, alike.
create or replace function public.levee_api_key_resolve(p_lead text, p_prefix text)
  returns table (id uuid, hash bytea, scope_key text, access text[], last_used_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select k.id, k.hash, k.scope_key, k.access, k.last_used_at from public.levee_api_key k
        where public.levee_api_key_resolver() and k.prefix = p_prefix and k.lead = p_lead
          and k.revoked_at is null and (k.expires_at is null or k.expires_at > now()) $$;
-- When a key was last used, to the hour: written only when it's that stale, so a busy key writes once an hour.
create or replace function public.levee_api_key_touch(p_id uuid) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_api_key_resolver() then
      raise exception 'A key''s use is recorded by Levee''s key unit' using errcode = '42501';
    end if;
    update public.levee_api_key k set last_used_at = now()
      where k.id = p_id and (k.last_used_at is null or k.last_used_at < now() - interval '1 hour');
  end $$;
revoke all on function public.levee_api_key_scope() from public;
revoke all on function public.levee_api_key_resolver() from public;
revoke all on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz) from public;
revoke all on function public.levee_api_key_revoke(uuid) from public;
revoke all on function public.levee_api_key_list() from public;
revoke all on function public.levee_api_key_resolve(text, text) from public;
revoke all on function public.levee_api_key_touch(uuid) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz), public.levee_api_key_revoke(uuid), public.levee_api_key_list(), public.levee_api_key_resolve(text, text), public.levee_api_key_touch(uuid) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_credential_lead (
  lead text primary key check (lead ~ '^[a-z][a-z0-9_]{1,14}_$'),
  kind text not null check (kind in ('api_key', 'registered_client', 'third_party_client')),
  issued boolean not null
);
create unique index if not exists levee_credential_lead_issued on public.levee_credential_lead (kind) where issued;
revoke all on table public.levee_credential_lead from public;
create or replace function public.levee_credential_leads() returns table (kind text, lead text, issued boolean)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select l.kind, l.lead, l.issued from public.levee_credential_lead l order by l.kind, l.lead $$;
revoke all on function public.levee_credential_leads() from public;
-- Each lead a credential still read was made under, its kind's, that the table doesn't list: every client Levee made (revoked
-- too), every live key; what the owner's write refuses to drop, and what a Host's start refuses to find.
-- plpgsql, whose body is read as it runs: the registered clients' table is made after this.
create or replace function public.levee_credential_leads_unlisted() returns table (kind text, lead text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select distinct h.kind, h.lead from (
        select 'registered_client'::text as kind, left(c.client_id, length(c.client_id) - 16) as lead
          from public.levee_registered_client c where not c.adopted
        union all
        select 'api_key'::text, k.lead from public.levee_api_key k
          where k.revoked_at is null and (k.expires_at is null or k.expires_at > now())) h
      where not exists (select from public.levee_credential_lead l where l.kind = h.kind and l.lead = h.lead)
      order by 1, 2;
  end $$;
revoke all on function public.levee_credential_leads_unlisted() from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_credential_leads(), public.levee_credential_leads_unlisted() to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_registered_client (
  id uuid primary key,
  client_id text not null unique check (client_id <> ''),
  hash bytea not null check (octet_length(hash) = 32),
  scope_key text not null check (scope_key <> ''),
  access text[] not null check (cardinality(access) > 0),
  issued_by text not null check (issued_by <> ''),
  issued_at timestamptz not null default now(),
  activated_at timestamptz,
  revoked_at timestamptz
);
create index if not exists levee_registered_client_scope on public.levee_registered_client (scope_key);
-- 0.12.0: a parent's client, bound to its parent in place of a scope key, never both.
alter table public.levee_registered_client alter column scope_key drop not null;
alter table public.levee_registered_client add column if not exists parent text check (parent <> '');
alter table public.levee_registered_client drop constraint if exists levee_registered_client_bound;
alter table public.levee_registered_client add constraint levee_registered_client_bound check (num_nonnulls(scope_key, parent) = 1);
create index if not exists levee_registered_client_parent on public.levee_registered_client (parent) where parent is not null;
-- 0.12.0: when a client was let in. Made with the column, so a rerun never lets in one still awaiting its hand-over; a
-- row from before was let in as it was issued, and a Host from before still issues clients let in at once.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_registered_client'::regclass
      and a.attname = 'handed_over_at' and not a.attisdropped) then
    alter table public.levee_registered_client add column handed_over_at timestamptz default now();
    update public.levee_registered_client set handed_over_at = issued_at;
  end if;
end $levee$;
-- 0.15.0: whether the owner adopted the client under the app's own id, which is what names its tokens' subject, never its id's
-- spelling. Made with the column: a row from before was adopted unless its id is one 0.14.0 made.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_registered_client'::regclass
      and a.attname = 'adopted' and not a.attisdropped) then
    alter table public.levee_registered_client add column adopted boolean not null default false;
    update public.levee_registered_client set adopted = client_id !~ '^lvs_[abcdefghijkmnpqrstuvwxyz23456789]{16}$';
  end if;
end $levee$;
revoke all on table public.levee_registered_client from public;
-- Where a client is issued, handed over, revoked or listed: a write's (or a read's) one scope key, or the parent a member's
-- transaction at its level is pinned to; never the platform's across every scope.
create or replace function public.levee_registered_client_at(p_write boolean, out o_scope text, out o_parent text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() then
      raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
    end if;
    if public.levee_scope() <> '' then
      o_scope := public.levee_scope();
    elsif coalesce(current_setting('levee.parent_member', true), '') <> '' then
      o_parent := public.levee_parent_membership_parent(p_write);
    else
      raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A client is registered and revoked in a write' using errcode = '25006';
    end if;
  end $$;
create or replace function public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean)
  returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_lead text;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    if v_subject = '' then
      raise exception 'A client is registered by a caller' using errcode = '42501';
    end if;
    -- An id of the app's own is the owner's to adopt; a write registers only one Levee made, under the app's issued lead,
    -- held until this commits so the owner's change of the leads waits for it.
    select l.lead into v_lead from public.levee_credential_lead l
      where l.kind = 'registered_client' and l.issued and starts_with(p_client_id, l.lead)
      for share;
    if v_lead is null or substr(p_client_id, length(v_lead) + 1) !~ '^[abcdefghijkmnpqrstuvwxyz23456789]{16}$' then
      raise exception 'A client is registered under an id Levee made, under the lead the app issues clients under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_registered_client (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
      values (p_id, p_client_id, p_hash, v_at.o_scope, v_at.o_parent, p_access, v_subject, case when p_handed_over then now() end);
  end $$;
-- 0.10.0's, kept for a Host from before: let in as it's issued.
create or replace function public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[])
  returns void language sql volatile security definer
  set search_path = public, pg_temp
  as $$ select public.levee_registered_client_issue(p_id, p_client_id, p_hash, p_access, true) $$;
-- A client of the write's scope or parent, awaiting its hand-over, let in: false when it isn't one.
create or replace function public.levee_registered_client_hand_over(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set handed_over_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.handed_over_at is null and c.revoked_at is null;
    return found;
  end $$;
-- A client of the write's scope or parent revoked: false when it isn't one, or was revoked already.
create or replace function public.levee_registered_client_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set revoked_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.revoked_at is null;
    return found;
  end $$;
-- 0.10.0's, kept for a Host from before: the transaction's scope's clients it can issue a token to, never their hash.
create or replace function public.levee_registered_client_list()
  returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at
        from public.levee_registered_client c
        where not public.levee_platform() and public.levee_scope() <> '' and c.scope_key = public.levee_scope()
          and not c.adopted and c.handed_over_at is not null
        order by c.issued_at, c.id $$;
-- The write's or read's scope's, or parent's, clients, never their hash.
create or replace function public.levee_registered_client_listed()
  returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz,
    handed_over_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(false);
    return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
      from public.levee_registered_client c
      where c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
      order by c.issued_at, c.id;
  end $$;
-- Whether the transaction is Levee's own clients unit: the platform's, as the system subject that reads clients.
create or replace function public.levee_registered_client_reader() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.clients' $$;
-- 0.10.0's, kept for a Host from before: a live client by its client id, of the rows such a Host can issue a token to
-- (a scope's, let in, under an id Levee made, whose subject is its id); nothing for any other, alike.
create or replace function public.levee_registered_client_resolve(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, access text[])
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.hash, c.scope_key, c.access from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id and c.revoked_at is null
          and not c.adopted and c.scope_key is not null and c.handed_over_at is not null $$;
-- 0.15.0's find and take answer whether the client was adopted: made again where they're from before.
do $levee$
begin
  if to_regprocedure('public.levee_registered_client_find(text)') is not null
      and pg_catalog.pg_get_function_result(to_regprocedure('public.levee_registered_client_find(text)')) not like '%adopted%' then
    drop function public.levee_registered_client_find(text);
  end if;
  if to_regprocedure('public.levee_registered_client_take(text)') is not null
      and pg_catalog.pg_get_function_result(to_regprocedure('public.levee_registered_client_take(text)')) not like '%adopted%' then
    drop function public.levee_registered_client_take(text);
  end if;
end $levee$;
-- The row holding a client id, revoked or not, so an id a row has held is never taken for another client.
create or replace function public.levee_registered_client_find(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.hash, c.scope_key, c.parent, c.access, c.handed_over_at is not null, c.revoked_at is not null, c.adopted
        from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id $$;
-- Whether a token's client is still live, by the id its token carries.
create or replace function public.levee_registered_client_live(p_id uuid) returns boolean language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_registered_client_reader()
          and exists (select from public.levee_registered_client c where c.id = p_id and c.revoked_at is null) $$;
-- 0.10.0's, kept for a Host from before: as levee_registered_client_take, of a scope's client alone.
create or replace function public.levee_registered_client_activate(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, access text[])
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and not c.adopted
        and c.scope_key is not null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.access;
  end $$;
-- A live client, let in, recorded active as its token is issued, its row locked until the unit commits: what the token
-- binds. One awaiting its hand-over is found by nothing here.
create or replace function public.levee_registered_client_take(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.parent, c.access, true, false, c.adopted;
  end $$;
-- 0.10.0's, which levee_registered_client_at took the place of: dropped once nothing calls it.
drop function if exists public.levee_registered_client_scope();
revoke all on function public.levee_registered_client_at(boolean) from public;
revoke all on function public.levee_registered_client_reader() from public;
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[]) from public;
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[], boolean) from public;
revoke all on function public.levee_registered_client_hand_over(uuid) from public;
revoke all on function public.levee_registered_client_revoke(uuid) from public;
revoke all on function public.levee_registered_client_list() from public;
revoke all on function public.levee_registered_client_resolve(text) from public;
revoke all on function public.levee_registered_client_live(uuid) from public;
revoke all on function public.levee_registered_client_activate(text) from public;
revoke all on function public.levee_registered_client_listed() from public;
revoke all on function public.levee_registered_client_find(text) from public;
revoke all on function public.levee_registered_client_take(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[]), public.levee_registered_client_revoke(uuid), public.levee_registered_client_list(), public.levee_registered_client_resolve(text), public.levee_registered_client_live(uuid), public.levee_registered_client_activate(text), public.levee_registered_client_issue(uuid, text, bytea, text[], boolean), public.levee_registered_client_hand_over(uuid), public.levee_registered_client_listed(), public.levee_registered_client_find(text), public.levee_registered_client_take(text) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_invitation (
  id uuid primary key,
  partition text not null check (partition <> ''),
  address text not null check (address <> ''),
  canonical text not null check (canonical <> ''),
  role text not null check (role <> ''),
  invited_by text not null check (invited_by <> ''),
  invited_at timestamptz not null default now(),
  expires_at timestamptz not null,
  state text not null default 'pending' check (state in ('pending', 'accepted', 'declined', 'revoked')),
  ended_at timestamptz,
  ended_by text
);
create unique index if not exists levee_invitation_pending on public.levee_invitation (partition, canonical) where state = 'pending';
create index if not exists levee_invitation_canonical on public.levee_invitation (canonical) where state = 'pending';
create index if not exists levee_invitation_ended on public.levee_invitation ((coalesce(ended_at, expires_at)));
revoke all on table public.levee_invitation from public;
-- The partition a person's joining write joins: its raw scope's, since levee_scope() answers none until it's pinned.
create or replace function public.levee_membership_joining(p_kind text) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> p_kind
      or public.levee_platform() or v_partition = '' or coalesce(current_setting('levee.subject', true), '') = '' then
      raise exception 'A partition is joined by a person''s joining write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A partition is joined in a write' using errcode = '25006';
    end if;
    return v_partition;
  end $$;
-- Whether anything was ever written in partition p_partition that a founding must not take over: an audited write
-- in it (one from before generations were counted included), a billed send or a once marker committed beside a write
-- that rolled back, or a row of it in any table this installation's levee_scope() isolates (a platform's write,
-- whose audit names no scope, a backfill's, raw SQL's). Read as the platform for the probe alone: the settings are
-- put back on the way out, and an error rolls them back with the statement. Answers yes or no, nothing of what it found.
create index if not exists levee_audit_partition on public.levee_audit (split_part(scope, ':', 1));
create or replace function public.levee_partition_written(p_partition text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_membered text := coalesce(current_setting('levee.membered', true), '');
  declare v_platform text := coalesce(current_setting('levee.platform', true), '');
  declare v_after text := replace(replace(replace(p_partition, '\', '\\'), '%', '\%'), '_', '\_') || ':%';
  declare v_written boolean;
  declare v_table record;
  begin
    perform set_config('levee.membered', 'off', true);
    perform set_config('levee.platform', 'on', true);
    v_written := exists (select 1 from public.levee_audit a
        where split_part(a.scope, ':', 1) = p_partition)
      or exists (select 1 from public.levee_billed_send b where b.scope = p_partition or b.scope like v_after)
      or exists (select 1 from public.levee_once o where o.scope = p_partition or o.scope like v_after);
    for v_table in
      select distinct p.polrelid::regclass as relation, a.attname as name, a.atttypid::regtype as type,
        pg_catalog.pg_get_expr(p.polqual, p.polrelid) like '%split_part(%' as partition_level, t.typcategory = 'S' as spelled
      from pg_catalog.pg_policy p
      join pg_catalog.pg_depend f on f.classid = 'pg_catalog.pg_policy'::regclass and f.objid = p.oid
        and f.refclassid = 'pg_catalog.pg_proc'::regclass and f.refobjid = 'public.levee_scope()'::regprocedure
      join pg_catalog.pg_depend c on c.classid = 'pg_catalog.pg_policy'::regclass and c.objid = p.oid
        and c.refclassid = 'pg_catalog.pg_class'::regclass and c.refobjid = p.polrelid and c.refobjsubid > 0
      join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = c.refobjsubid
      join pg_catalog.pg_type t on t.oid = a.atttypid
      where p.polname in ('levee_scope', 'levee_partition_read') and p.polrelid <> 'public.levee_audit'::regclass
    loop
      exit when v_written;
      -- Judged by the column's own text, byte for byte, as its policy reads it (LeveeSchema.Keyed): a row of '1' is
      -- no row of '01'. A column of the whole scope that spells its keys holds the partition's modes too (acme:live).
      if not v_table.partition_level and v_table.spelled then
        execute format('select exists (select 1 from %1$s where (%2$I = $1 and %2$I::text = $1 collate "C") or %2$I::text collate "C" like $2)',
          v_table.relation, v_table.name) into v_written using p_partition, v_after;
      else
        -- Its type's own equality first, which its index answers; a key that isn't a value of the type names none of its rows.
        continue when not pg_catalog.pg_input_is_valid(p_partition, v_table.type::text);
        execute format('select exists (select 1 from %1$s where %2$I = $1::%3$s and %2$I::text = $1 collate "C")', v_table.relation, v_table.name, v_table.type)
          into v_written using p_partition;
      end if;
    end loop;
    perform set_config('levee.platform', v_platform, true);
    perform set_config('levee.membered', v_membered, true);
    return v_written;
  end $$;
revoke all on function public.levee_partition_written(text) from public;
-- The caller the transaction's partition's first member, as p_top: after the partition's turn, refused where it has a
-- member or anything was ever written in it. Answers the caller's own role when they became a member while it waited.
create or replace function public.levee_membership_found(p_top text) returns table (o_role text, o_joined boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_joining('found');
  declare v_subject text := current_setting('levee.subject', true);
  declare v_role text;
  begin
    if coalesce(p_top, '') = '' then
      raise exception 'A partition is founded as its top role' using errcode = '22023';
    end if;
    -- The mapping's lock before the turn, as a move takes it before the mapping's rows: a partition under a parent
    -- is that parent's, so it's taken.
    perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || v_partition, 0));
    perform public.levee_membership_turn(v_partition);
    select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    if v_role is null then
      if exists (select 1 from public.levee_membership m where m.partition = v_partition)
        or exists (select 1 from public.levee_read_generation g where g.partition = v_partition)
        or exists (select 1 from public.levee_scope_parent p where p.partition = v_partition)
        or public.levee_partition_written(v_partition) then
        raise exception 'The partition % is taken', v_partition using errcode = 'LV002';
      end if;
      insert into public.levee_membership (partition, subject, role) values (v_partition, v_subject, p_top);
    end if;
    perform set_config('levee.member', '=' || v_partition, true);
    return query select coalesce(v_role, p_top), v_role is null;
  end $$;
-- The caller a member of the transaction's partition by the pending invitation to one of p_addresses (canonical) it
-- names, of the declared p_roles, the highest first: after the partition's turn, refused where none does, and where it
-- would leave the partition with no p_top. A member already (pinned, or made one while it waited) keeps their role, and
-- the invitation to them is accepted.
create or replace function public.levee_invitation_accept(p_addresses text[], p_roles text[], p_top text)
  returns table (o_role text, o_joined boolean) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_joining('invited');
  declare v_subject text := current_setting('levee.subject', true);
  -- Pinned by their own row: a role their parent's membership alone gives holds no row of the partition's.
  declare v_pinned boolean := coalesce(current_setting('levee.member', true), '') = '=' || v_partition
    and coalesce(current_setting('levee.member_inherited', true), '') <> 'on';
  declare v_role text;
  declare v_id uuid;
  declare v_invited text;
  begin
    if coalesce(p_top, '') = '' or p_roles is null then
      raise exception 'A partition is joined as a declared role' using errcode = '22023';
    end if;
    -- A member pinned as the unit of work opened holds their row for share: taking the turn after it could wait on a
    -- revoke that holds the turn and waits for that row.
    if not v_pinned then
      perform public.levee_membership_turn(v_partition);
    end if;
    select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    if v_role is not null then
      update public.levee_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
        where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
          and i.expires_at > clock_timestamp();
      perform set_config('levee.member', '=' || v_partition, true);
      return query select v_role, false;
      return;
    end if;
    select i.id, i.role into v_id, v_invited from public.levee_invitation i
      where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
        and i.expires_at > clock_timestamp() and i.role = any (p_roles)
      order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
    if v_id is null then
      raise exception 'No invitation to the partition % names the caller', v_partition using errcode = 'LV003';
    end if;
    insert into public.levee_membership (partition, subject, role) values (v_partition, v_subject, v_invited);
    if not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
    update public.levee_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
      where i.partition = v_partition and i.canonical = any (p_addresses) and i.state = 'pending' and i.expires_at > clock_timestamp();
    perform set_config('levee.member', '=' || v_partition, true);
    return query select v_invited, true;
  end $$;
-- Who may change a partition's invitations: a write in that partition, never the platform's across every scope.
create or replace function public.levee_invitation_partition(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An invitation is a partition''s' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'An invitation is changed in a write' using errcode = '25006';
    end if;
    return split_part(public.levee_scope(), ':', 1);
  end $$;
-- The pending invitation to p_canonical in the transaction's partition, if there's one, its address's turn held until
-- the transaction ends: so the id a delivery is made with is the one the invitation keeps.
create or replace function public.levee_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_invitation:' || v_partition || ':' || coalesce(p_canonical, ''), 0));
    -- Held until the transaction ends, so no accept, revoke or decline ends it before it's refreshed.
    select i.id into v_id from public.levee_invitation i where i.partition = v_partition and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;
-- p_address invited to the transaction's partition as p_role, the pending invitation to it refreshed if there's one, by
-- the transaction's subject; and a few invitations long ended, anyone's, removed.
create or replace function public.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
    end if;
    delete from public.levee_invitation i where i.ctid = any (array(
      select o.ctid from public.levee_invitation o
      where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 100 for update skip locked));
    return query
      with invited as (
        insert into public.levee_invitation as i (id, partition, address, canonical, role, invited_by, expires_at)
          values (p_id, v_partition, p_address, p_canonical, p_role, v_subject, p_expires)
          on conflict (partition, canonical) where state = 'pending' do update
            set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;
-- A pending invitation of the transaction's partition revoked: false when it has none by that id.
create or replace function public.levee_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  begin
    update public.levee_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.partition = v_partition and i.state = 'pending';
    return found;
  end $$;
-- The transaction's partition's invitations, one past its expiry as expired.
create or replace function public.levee_invitation_list()
  returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(false);
  begin
    return query select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_invitation i where i.partition = v_partition
      order by i.invited_at desc, i.id;
  end $$;
-- Whether the transaction is a person's own, in no partition: where they read and decline invitations to them.
create or replace function public.levee_invitation_own(p_write boolean) returns void language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.scope', true), '') <> ''
      or public.levee_platform() or coalesce(current_setting('levee.subject', true), '') = ''
      or coalesce(current_setting('levee.parent_member', true), '') <> '' then
      raise exception 'A person''s own invitations are theirs to read and decline' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'An invitation is declined in a write' using errcode = '25006';
    end if;
  end $$;
-- The pending invitations to p_addresses (the calling person's verified ones, canonical), across every partition.
create or replace function public.levee_invitation_mine(p_addresses text[])
  returns table (id uuid, partition text, role text, expires_at timestamptz) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.partition, i.role, i.expires_at from public.levee_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;
-- A pending invitation to one of p_addresses declined by the calling person: false when none of theirs is by that id.
create or replace function public.levee_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;
-- Invitations long ended or expired, removed a batch at a time: the jobs' sweep's, and each invitation's.
create or replace function public.levee_invitation_sweep() returns integer language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_removed integer;
  declare v_parents integer;
  begin
    delete from public.levee_invitation i where i.ctid = any (array(
      select o.ctid from public.levee_invitation o
      where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 1000 for update skip locked));
    get diagnostics v_removed = row_count;
    if to_regclass('public.levee_parent_invitation') is not null then
      delete from public.levee_parent_invitation i where i.ctid = any (array(
        select o.ctid from public.levee_parent_invitation o
        where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 1000 for update skip locked));
      get diagnostics v_parents = row_count;
      v_removed := v_removed + v_parents;
    end if;
    return v_removed;
  end $$;
revoke all on function public.levee_membership_joining(text) from public;
revoke all on function public.levee_membership_found(text) from public;
revoke all on function public.levee_invitation_accept(text[], text[], text) from public;
revoke all on function public.levee_invitation_partition(boolean) from public;
revoke all on function public.levee_invitation_slot(text) from public;
revoke all on function public.levee_invitation_invite(uuid, text, text, text, timestamptz) from public;
revoke all on function public.levee_invitation_revoke(uuid) from public;
revoke all on function public.levee_invitation_list() from public;
revoke all on function public.levee_invitation_own(boolean) from public;
revoke all on function public.levee_invitation_mine(text[]) from public;
revoke all on function public.levee_invitation_decline(uuid, text[]) from public;
revoke all on function public.levee_invitation_sweep() from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_found(text), public.levee_invitation_accept(text[], text[], text), public.levee_invitation_slot(text), public.levee_invitation_invite(uuid, text, text, text, timestamptz), public.levee_invitation_revoke(uuid), public.levee_invitation_list(), public.levee_invitation_mine(text[]), public.levee_invitation_decline(uuid, text[]) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_parent_membership (
  parent text not null check (parent <> ''),
  subject text not null check (subject <> ''),
  role text not null check (role <> ''),
  granted_at timestamptz not null default now(),
  primary key (parent, subject)
);
create index if not exists levee_parent_membership_subject on public.levee_parent_membership (subject);
revoke all on table public.levee_parent_membership from public;
create table if not exists public.levee_parent_invitation (
  id uuid primary key,
  parent text not null check (parent <> ''),
  address text not null check (address <> ''),
  canonical text not null check (canonical <> ''),
  role text not null check (role <> ''),
  invited_by text not null check (invited_by <> ''),
  invited_at timestamptz not null default now(),
  expires_at timestamptz not null,
  state text not null default 'pending' check (state in ('pending', 'accepted', 'declined', 'revoked')),
  ended_at timestamptz,
  ended_by text
);
create unique index if not exists levee_parent_invitation_pending on public.levee_parent_invitation (parent, canonical) where state = 'pending';
create index if not exists levee_parent_invitation_canonical on public.levee_parent_invitation (canonical) where state = 'pending';
create index if not exists levee_parent_invitation_ended on public.levee_parent_invitation ((coalesce(ended_at, expires_at)));
revoke all on table public.levee_parent_invitation from public;
-- p_key as a column of p_type spells it, so two spellings of one value ('01' and 1) are one key: only for a type
-- whose every value has one text spelling. Null for a key that isn't one of the type's values.
create or replace function public.levee_key_spelled(p_key text, p_type regtype, p_deterministic boolean) returns text language plpgsql stable
  set search_path = public, pg_temp
  as $$
  declare v_spelled text;
  begin
    if p_type in ('text'::regtype, 'character varying'::regtype) then
      if not p_deterministic then
        raise exception 'A key compared by a nondeterministic collation has more than one spelling of a value' using errcode = '0A000';
      end if;
      return p_key;
    end if;
    if p_type not in ('uuid'::regtype, 'smallint'::regtype, 'integer'::regtype, 'bigint'::regtype) then
      raise exception 'A key of type % has more than one spelling of a value', p_type using errcode = '0A000';
    end if;
    if not pg_catalog.pg_input_is_valid(p_key, p_type::text) then
      return null;
    end if;
    execute format('select ($1::%s)::text', p_type) into v_spelled using p_key;
    return v_spelled;
  end $$;
-- p_parent as the declared parent column spells it, as given where none is declared; refused where it's no value of the column's type.
create or replace function public.levee_parent_key(p_parent text) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_type regtype;
  declare v_deterministic boolean;
  declare v_key text;
  begin
    select a.atttypid::regtype, coalesce(c.collisdeterministic, true) into v_type, v_deterministic
      from public.levee_scope_parents_source s
      join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname = s.parent_column
      left join pg_catalog.pg_collation c on c.oid = a.attcollation;
    if coalesce(p_parent, '') = '' then
      raise exception 'A parent is named' using errcode = '22023';
    end if;
    if v_type is null then
      return p_parent;
    end if;
    v_key := public.levee_key_spelled(p_parent, v_type, v_deterministic);
    if coalesce(v_key, '') = '' then
      raise exception 'invalid input syntax for the parent column''s type %: "%"', v_type, p_parent using errcode = '22P02';
    end if;
    return v_key;
  end $$;
-- A partition is the transaction's key as it's spelled, as every policy compares it (0.15.0): none is respelled.
drop function if exists public.levee_partition_key(text);
-- One change to a parent's memberships at a time, until its transaction ends.
create or replace function public.levee_parent_membership_turn(p_parent text) returns void language sql volatile
  set search_path = public, pg_temp
  as $$ select pg_advisory_xact_lock(hashtextextended('levee_parent_membership:' || p_parent, 0)) $$;
-- Whether p_partition has a holder of p_top, its own or through its parent's membership.
create or replace function public.levee_membership_top_held(p_partition text, p_top text) returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select exists (select 1 from public.levee_membership m where m.partition = p_partition and m.role = p_top)
    or exists (select 1 from public.levee_scope_parent p join public.levee_parent_membership g on g.parent = p.parent
               where p.partition = p_partition and g.role = p_top) $$;
-- A member's role in the transaction's partition, its own and the one its parent's membership gives, pinning the
-- transaction to the partition where either is found, and its parent (none included), in
-- one look at the mapping: a write holds its own row, the mapping's and the parent's membership row for share, so a
-- revoke or a move waits for its commit. levee.member_inherited says the role is the parent's alone.
create or replace function public.levee_membership_pin_inherited() returns table (o_role text, o_parent_role text)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_write boolean := current_setting('transaction_read_only') <> 'on';
  declare v_role text;
  declare v_parent text;
  declare v_parent_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform() or v_partition = '' or v_subject = '' then
      return query select null::text, null::text;
      return;
    end if;
    if v_write then
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    else
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject;
    end if;
    -- A founding takes the mapping's lock before it reads the mapping, as levee_membership_found does again.
    if coalesce(current_setting('levee.joining', true), '') = 'found' then
      perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || v_partition, 0));
    end if;
    if v_write then
      select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition for share;
    else
      select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition;
    end if;
    if v_parent is not null then
      if v_write then
        select g.role into v_parent_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
      else
        select g.role into v_parent_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
      end if;
    end if;
    perform set_config('levee.parent', '=' || coalesce(v_parent, ''), true);
    if v_role is not null or v_parent_role is not null then
      perform set_config('levee.member', '=' || v_partition, true);
      perform set_config('levee.member_inherited', case when v_role is null then 'on' else '' end, true);
    end if;
    return query select v_role, v_parent_role;
  end $$;
-- A member's role at p_parent's level, pinning the transaction to that parent: a write after the parent's turn, its row
-- held for share; null, pinning nothing, where they hold none or the transaction isn't a member's at no partition.
create or replace function public.levee_parent_membership_pin(p_parent text) returns text language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_parent text;
  declare v_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform()
      or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      return null;
    end if;
    v_parent := public.levee_parent_key(p_parent);
    if current_setting('transaction_read_only') = 'on' then
      select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
    else
      perform public.levee_parent_membership_turn(v_parent);
      select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
    end if;
    if v_role is not null then
      perform set_config('levee.parent', '=' || v_parent, true);
      perform set_config('levee.parent_member', '=' || v_parent, true);
    end if;
    return v_role;
  end $$;
-- The parent a member's transaction at its level is pinned to: refused for any other.
create or replace function public.levee_parent_membership_parent(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_pinned text := coalesce(current_setting('levee.parent_member', true), '');
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform()
      or coalesce(current_setting('levee.scope', true), '') <> '' or length(v_pinned) <= 1
      or v_pinned <> coalesce(current_setting('levee.parent', true), '') then
      raise exception 'A parent''s members are reached by its member, at its level' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
    end if;
    return substr(v_pinned, 2);
  end $$;
-- A parent's members, its memberships changed and its invitations made, listed and revoked, by the parent's spelled key:
-- what a member's call at its level and the platform's naming the parent both do, so they hold one rule. Neither
-- checks who calls nor takes the parent's turn, so they're granted to no one.
create or replace function public.levee_parent_members_of(p_parent text) returns table (subject text, role text) language sql stable
  set search_path = public, pg_temp
  as $$ select g.subject, g.role from public.levee_parent_membership g where g.parent = p_parent order by g.subject $$;
-- p_subject a member of p_parent as p_role, leaving it a holder of p_top.
create or replace function public.levee_parent_membership_set(p_parent text, p_subject text, p_role text, p_top text) returns void language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    insert into public.levee_parent_membership as g (parent, subject, role) values (p_parent, p_subject, p_role)
      on conflict (parent, subject) do update set role = excluded.role,
        granted_at = case when g.role = excluded.role then g.granted_at else now() end;
    if not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and g.role = p_top) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;
-- p_subject no longer a member of p_parent: false when it wasn't one; refused where it was the last holder of p_top.
create or replace function public.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_was text;
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    delete from public.levee_parent_membership g where g.parent = p_parent and g.subject = p_subject returning g.role into v_was;
    if v_was = p_top and not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and g.role = p_top) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;
-- The pending invitation to p_canonical at p_parent, its address's turn held until the transaction ends.
create or replace function public.levee_parent_invitation_pending(p_parent text, p_canonical text) returns uuid language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_parent_invitation:' || p_parent || ':' || coalesce(p_canonical, ''), 0));
    select i.id into v_id from public.levee_parent_invitation i where i.parent = p_parent and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;
create or replace function public.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
    end if;
    return query
      with invited as (
        insert into public.levee_parent_invitation as i (id, parent, address, canonical, role, invited_by, expires_at)
          values (p_id, p_parent, p_address, p_canonical, p_role, v_subject, p_expires)
          on conflict (parent, canonical) where state = 'pending' do update
            set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;
create or replace function public.levee_parent_invitation_end(p_parent text, p_id uuid) returns boolean language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    update public.levee_parent_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.parent = p_parent and i.state = 'pending';
    return found;
  end $$;
create or replace function public.levee_parent_invitations_of(p_parent text)
  returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language sql stable
  set search_path = public, pg_temp
  as $$ select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_parent_invitation i where i.parent = p_parent
      order by i.invited_at desc, i.id $$;
create or replace function public.levee_parent_membership_list() returns table (subject text, role text) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_membership_parent(false));
  end $$;
-- p_subject a member of the pinned parent as p_role, leaving it a holder of p_top. Its turn was taken as the write was pinned.
create or replace function public.levee_parent_membership_grant(p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_membership_parent(true), p_subject, p_role, p_top);
  end $$;
-- p_subject no longer a member of the pinned parent, its turn taken as it was pinned: false when it wasn't one.
create or replace function public.levee_parent_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_membership_parent(true), p_subject, p_top);
  end $$;
-- The calling member's own parents: only in a member's transaction at no partition and no parent.
create or replace function public.levee_parent_membership_mine() returns table (parent text, role text) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select g.parent, g.role from public.levee_parent_membership g
        where coalesce(current_setting('levee.membered', true), '') = 'on'
          and coalesce(current_setting('levee.scope', true), '') = '' and not public.levee_platform()
          and coalesce(current_setting('levee.parent_member', true), '') = ''
          and g.subject = coalesce(current_setting('levee.subject', true), '')
        order by g.parent $$;
-- p_subject the first member of p_parent, as p_top: from a platform write (the one that makes the parent's row), after
-- the parent's turn, refused where it has a member.
create or replace function public.levee_parent_membership_found(p_parent text, p_subject text, p_top text) returns text language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text;
  begin
    if not public.levee_platform() then
      raise exception 'A parent''s first member is made by the platform''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s first member is made in a write' using errcode = '25006';
    end if;
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    perform public.levee_parent_membership_turn(v_parent);
    if exists (select 1 from public.levee_parent_membership g where g.parent = v_parent) then
      raise exception 'The parent % has its members', v_parent using errcode = 'LV002';
    end if;
    insert into public.levee_parent_membership (parent, subject, role) values (v_parent, p_subject, p_top);
    return v_parent;
  end $$;
-- The pending invitation to p_canonical at the pinned parent, its address's turn held until the transaction ends.
create or replace function public.levee_parent_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_pending(public.levee_parent_membership_parent(true), p_canonical);
  end $$;
create or replace function public.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_membership_parent(true), p_id, p_address, p_canonical, p_role, p_expires);
  end $$;
create or replace function public.levee_parent_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_membership_parent(true), p_id);
  end $$;
create or replace function public.levee_parent_invitation_list()
  returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_membership_parent(false));
  end $$;
-- p_parent as its column spells it, named by the platform's transaction (0.12.0): refused in any other, and a change
-- in a read. A write takes the parent's turn, as a member's is taken as it's pinned, before its address's or its rows.
create or replace function public.levee_parent_admin(p_parent text, p_write boolean) returns text language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text;
  begin
    if not public.levee_platform() then
      raise exception 'A parent named by its key is administered by the platform''s operation' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    if p_write then
      perform public.levee_parent_membership_turn(v_parent);
    end if;
    return v_parent;
  end $$;
create or replace function public.levee_parent_membership_admin_list(p_parent text) returns table (subject text, role text) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_admin(p_parent, false));
  end $$;
create or replace function public.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_admin(p_parent, true), p_subject, p_role, p_top);
  end $$;
create or replace function public.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_admin(p_parent, true), p_subject, p_top);
  end $$;
-- The parent as its column spells it, which its delivery names, and its pending invitation to p_canonical.
create or replace function public.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) returns table (o_parent text, o_id uuid)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text := public.levee_parent_admin(p_parent, true);
  begin
    return query select v_parent, public.levee_parent_invitation_pending(v_parent, p_canonical);
  end $$;
create or replace function public.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_admin(p_parent, true), p_id, p_address, p_canonical, p_role, p_expires);
  end $$;
create or replace function public.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_admin(p_parent, true), p_id);
  end $$;
create or replace function public.levee_parent_invitation_admin_list(p_parent text)
  returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_admin(p_parent, false));
  end $$;
-- The caller a member of p_parent by the pending invitation to one of p_addresses it names, of the declared p_roles, the
-- highest first, after the parent's turn; refused where none does, and where it would leave the parent with no p_top.
-- A member already keeps their role, and the invitation to them is accepted.
create or replace function public.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text)
  returns table (o_role text, o_joined boolean) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_parent text;
  declare v_role text;
  declare v_id uuid;
  declare v_invited text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> 'invited'
      or public.levee_platform() or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      raise exception 'A parent is joined by a person''s joining write at its level' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent is joined in a write' using errcode = '25006';
    end if;
    if coalesce(p_top, '') = '' or p_roles is null then
      raise exception 'A parent is joined as a declared role' using errcode = '22023';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    perform public.levee_parent_membership_turn(v_parent);
    select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
    if v_role is null then
      select i.id, i.role into v_id, v_invited from public.levee_parent_invitation i
        where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
          and i.expires_at > clock_timestamp() and i.role = any (p_roles)
        order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
      if v_id is null then
        raise exception 'No invitation to the parent % names the caller', v_parent using errcode = 'LV003';
      end if;
      insert into public.levee_parent_membership (parent, subject, role) values (v_parent, v_subject, v_invited);
      if not exists (select 1 from public.levee_parent_membership g where g.parent = v_parent and g.role = p_top) then
        raise exception 'The parent would have no %', p_top using errcode = 'LV001';
      end if;
    end if;
    update public.levee_parent_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
      where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp();
    perform set_config('levee.parent', '=' || v_parent, true);
    perform set_config('levee.parent_member', '=' || v_parent, true);
    return query select coalesce(v_role, v_invited), v_role is null;
  end $$;
-- The pending invitations to p_addresses (the calling person's verified ones, canonical), at every parent.
create or replace function public.levee_parent_invitation_mine(p_addresses text[])
  returns table (id uuid, parent text, role text, expires_at timestamptz) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.parent, i.role, i.expires_at from public.levee_parent_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;
create or replace function public.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_parent_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;
revoke all on function public.levee_key_spelled(text, regtype, boolean) from public;
revoke all on function public.levee_parent_key(text) from public;
revoke all on function public.levee_parent_membership_turn(text) from public;
revoke all on function public.levee_membership_top_held(text, text) from public;
revoke all on function public.levee_membership_pin_inherited() from public;
revoke all on function public.levee_parent_membership_pin(text) from public;
revoke all on function public.levee_parent_membership_list() from public;
revoke all on function public.levee_parent_membership_grant(text, text, text) from public;
revoke all on function public.levee_parent_membership_revoke(text, text) from public;
revoke all on function public.levee_parent_membership_mine() from public;
revoke all on function public.levee_parent_membership_found(text, text, text) from public;
revoke all on function public.levee_parent_invitation_slot(text) from public;
revoke all on function public.levee_parent_invitation_invite(uuid, text, text, text, timestamptz) from public;
revoke all on function public.levee_parent_invitation_revoke(uuid) from public;
revoke all on function public.levee_parent_invitation_list() from public;
revoke all on function public.levee_parent_invitation_accept(text, text[], text[], text) from public;
revoke all on function public.levee_parent_invitation_mine(text[]) from public;
revoke all on function public.levee_parent_invitation_decline(uuid, text[]) from public;
revoke all on function public.levee_parent_membership_parent(boolean) from public;
revoke all on function public.levee_parent_members_of(text) from public;
revoke all on function public.levee_parent_membership_set(text, text, text, text) from public;
revoke all on function public.levee_parent_membership_unset(text, text, text) from public;
revoke all on function public.levee_parent_invitation_pending(text, text) from public;
revoke all on function public.levee_parent_invitation_put(text, uuid, text, text, text, timestamptz) from public;
revoke all on function public.levee_parent_invitation_end(text, uuid) from public;
revoke all on function public.levee_parent_invitations_of(text) from public;
revoke all on function public.levee_parent_admin(text, boolean) from public;
revoke all on function public.levee_parent_membership_admin_list(text) from public;
revoke all on function public.levee_parent_membership_admin_grant(text, text, text, text) from public;
revoke all on function public.levee_parent_membership_admin_revoke(text, text, text) from public;
revoke all on function public.levee_parent_invitation_admin_slot(text, text) from public;
revoke all on function public.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz) from public;
revoke all on function public.levee_parent_invitation_admin_revoke(text, uuid) from public;
revoke all on function public.levee_parent_invitation_admin_list(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_pin_inherited(), public.levee_parent_membership_pin(text), public.levee_parent_membership_list(), public.levee_parent_membership_grant(text, text, text), public.levee_parent_membership_revoke(text, text), public.levee_parent_membership_mine(), public.levee_parent_membership_found(text, text, text), public.levee_parent_invitation_slot(text), public.levee_parent_invitation_invite(uuid, text, text, text, timestamptz), public.levee_parent_invitation_revoke(uuid), public.levee_parent_invitation_list(), public.levee_parent_invitation_accept(text, text[], text[], text), public.levee_parent_invitation_mine(text[]), public.levee_parent_invitation_decline(uuid, text[]), public.levee_parent_membership_admin_list(text), public.levee_parent_membership_admin_grant(text, text, text, text), public.levee_parent_membership_admin_revoke(text, text, text), public.levee_parent_invitation_admin_slot(text, text), public.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz), public.levee_parent_invitation_admin_revoke(text, uuid), public.levee_parent_invitation_admin_list(text) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_quota (
  name text not null,
  key text not null,
  window_start timestamptz not null,
  expires_at timestamptz not null,
  count integer not null,
  primary key (name, key, window_start)
);
create index if not exists levee_quota_expires_at on public.levee_quota (expires_at);
revoke all on public.levee_quota from public;
-- The secret a member's value is keyed by (0.10.0): made once with the schema and kept, so every Host, of any
-- release, counts one value under one key through every window. Only the owner reads it, and only the count's
-- functions, which run as the owner, use it.
create table if not exists public.levee_quota_secret (
  one boolean primary key default true check (one),
  secret bytea not null check (octet_length(secret) = 64)
);
revoke all on public.levee_quota_secret from public;
insert into public.levee_quota_secret (secret)
  select decode(replace(gen_random_uuid()::text || gen_random_uuid()::text || gen_random_uuid()::text || gen_random_uuid()::text, '-', ''), 'hex')
  on conflict (one) do nothing;
-- Counts one call under its key: null when it's within the limit, otherwise the seconds until the window ends. The
-- window is the database's clock's, on the epoch's multiples of its length. A call waiting on another's count past
-- the lock's timeout (a nested call of the same quota, whose caller holds the row to its commit) is refused, never
-- waited on.
create or replace function public.levee_quota_count(p_name text, p_key text, p_limit integer, p_window integer)
  returns double precision language plpgsql set search_path = public, pg_temp set lock_timeout = '5s'
  as $$
  declare v_start timestamptz := to_timestamp(floor(extract(epoch from clock_timestamp()) / p_window) * p_window);
  declare v_count integer;
  begin
    if p_limit < 1 or p_window < 1 then
      raise exception 'A quota allows at least one call in a window of at least a second';
    end if;
    insert into public.levee_quota as q (name, key, window_start, expires_at, count)
      values (p_name, p_key, v_start, v_start + make_interval(secs => p_window), 1)
      on conflict (name, key, window_start) do update set count = q.count + 1 where q.count < p_limit
      returning q.count into v_count;
    if v_count is not null then
      return null;
    end if;
    return greatest(extract(epoch from v_start + make_interval(secs => p_window) - clock_timestamp()), 0);
  end $$;
revoke all on function public.levee_quota_count(text, text, integer, integer) from public;
create or replace function public.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer)
  returns double precision language plpgsql security definer set search_path = public, pg_temp set lock_timeout = '5s'
  as $$
  declare v_key text;
  begin
    v_key := case p_by
      when 'subject' then 's:' || p_subject
      when 'scope' then 'c:' || nullif(public.levee_scope(), '')
    end;
    if v_key is null then
      raise exception 'A quota counted by % has nothing to count by in this transaction', p_by;
    end if;
    return public.levee_quota_count(p_name, v_key, p_limit, p_window);
  end $$;
-- A member's value, as the SHA-256 the Host sends of it, keyed with the quota's name, where it's counted (a scope,
-- none, the platform's) and the transaction's scope: HMAC-SHA256 by the schema's secret, so the row names no value,
-- one quota's, place's or tenant's row matches no other's, and a copy of the table without the secret reverses none.
create or replace function public.levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer)
  returns double precision language plpgsql security definer set search_path = public, pg_temp set lock_timeout = '5s'
  as $$
  declare v_scope text := coalesce(public.levee_scope(), '');
  declare v_secret bytea;
  declare v_inner bytea;
  declare v_outer bytea;
  begin
    if octet_length(p_value) is distinct from 32 then
      raise exception 'A quota counts a member by the SHA-256 of its value';
    end if;
    if p_where is distinct from (case when public.levee_platform() then 'platform' when v_scope <> '' then 'scope' else 'unscoped' end) then
      raise exception 'A quota counted % is counted elsewhere in this transaction', p_where;
    end if;
    select s.secret into strict v_secret from public.levee_quota_secret s;
    v_inner := v_secret;
    v_outer := v_secret;
    for i in 0..63 loop
      v_inner := set_byte(v_inner, i, get_byte(v_secret, i) # 54);
      v_outer := set_byte(v_outer, i, get_byte(v_secret, i) # 92);
    end loop;
    -- Text never holds a zero byte, so each part ends where its zero does.
    return public.levee_quota_count(p_name, 'v:' || encode(sha256(v_outer || sha256(v_inner
      || convert_to(p_name, 'UTF8') || '\x00'::bytea || convert_to(p_where, 'UTF8') || '\x00'::bytea
      || convert_to(v_scope, 'UTF8') || '\x00'::bytea || p_value)), 'hex'), p_limit, p_window);
  end $$;
revoke all on function public.levee_quota_take_value(text, text, bytea, integer, integer) from public;
revoke all on function public.levee_quota_take(text, text, text, integer, integer) from public;
-- Counted across the transaction's parent, as the database pins it (0.12.0), or across the platform: never a
-- parent the Host or the caller names. A transaction under no parent has nothing to count by.
create or replace function public.levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer)
  returns double precision language plpgsql security definer set search_path = public, pg_temp set lock_timeout = '5s'
  as $$
  declare v_key text;
  begin
    if p_across = 'parent' then
      v_key := 'p:' || nullif(public.levee_parent(), '');
      if v_key is null then
        raise exception 'A quota counted by its parent has none in this transaction' using errcode = 'LV009';
      end if;
    elsif p_across = 'platform' then
      v_key := 'g:';
    else
      raise exception 'A quota is counted across a parent or the platform, not %', coalesce(p_across, 'nothing') using errcode = '22023';
    end if;
    return public.levee_quota_count(p_name, v_key, p_limit, p_window);
  end $$;
revoke all on function public.levee_quota_take_across(text, text, integer, integer) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_quota_take(text, text, text, integer, integer), '
      || 'public.levee_quota_take_value(text, text, bytea, integer, integer), '
      || 'public.levee_quota_take_across(text, text, integer, integer) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_vendor_key_secret (
  one boolean primary key default true check (one),
  secret bytea not null check (octet_length(secret) = 32)
);
revoke all on public.levee_vendor_key_secret from public;
insert into public.levee_vendor_key_secret (secret)
  select decode(replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', ''), 'hex')
  on conflict (one) do nothing;
create or replace function public.levee_vendor_key_secret() returns bytea
  language sql stable security definer set search_path = public, pg_temp
  as $$ select secret from public.levee_vendor_key_secret $$;
revoke all on function public.levee_vendor_key_secret() from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_vendor_key_secret() to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_staff (
  id uuid primary key,
  address text check (address <> ''),
  domain text check (domain <> ''),
  subject text check (subject <> ''),
  granted_by text not null check (granted_by <> ''),
  granted_at timestamptz not null default now(),
  revoked_at timestamptz,
  check ((address is null) <> (domain is null)),
  check (subject is null or address is not null)
);
create unique index if not exists levee_staff_live_address on public.levee_staff (address) where revoked_at is null and address is not null;
create unique index if not exists levee_staff_live_domain on public.levee_staff (domain) where revoked_at is null and domain is not null;
create index if not exists levee_staff_subject on public.levee_staff (subject) where subject is not null;
create table if not exists public.levee_staff_link (
  staff uuid not null references public.levee_staff (id),
  subject text not null check (subject <> ''),
  linked_at timestamptz not null default now(),
  primary key (staff, subject)
);
create index if not exists levee_staff_link_subject on public.levee_staff_link (subject);
revoke all on table public.levee_staff from public;
revoke all on table public.levee_staff_link from public;
-- Staff are the platform's: a tenant's operation, or a read for a grant, reaches none.
create or replace function public.levee_staff_platform(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if not public.levee_platform() or v_subject = '' then
      raise exception 'Staff are granted, revoked and listed by the platform' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'Staff are granted and revoked in a write' using errcode = '25006';
    end if;
    return v_subject;
  end $$;
create or replace function public.levee_staff_subjects(p_id uuid, p_subject text) returns text[] language sql stable
  set search_path = public, pg_temp
  as $$ select case when p_subject is not null then array[p_subject]
             else coalesce((select array_agg(l.subject order by l.linked_at, l.subject) from public.levee_staff_link l where l.staff = p_id), '{}') end $$;
-- A grant of p_address (canonical) or p_domain (upper-cased): the live one already there for it, else a new one as p_id.
create or replace function public.levee_staff_grant(p_id uuid, p_address text, p_domain text)
  returns table (id uuid, granted_by text, granted_at timestamptz, subjects text[]) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  declare v_subject text := public.levee_staff_platform(true);
  begin
    insert into public.levee_staff (id, address, domain, granted_by) values (p_id, p_address, p_domain, v_subject)
      on conflict do nothing;
    return query select s.id, s.granted_by, s.granted_at, public.levee_staff_subjects(s.id, s.subject) from public.levee_staff s
      where s.revoked_at is null and (s.address = p_address or s.domain = p_domain);
  end $$;
-- A live grant revoked, its row locked against a match in flight: false when there's none live by that id.
create or replace function public.levee_staff_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_staff_platform(true);
    update public.levee_staff s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
    return found;
  end $$;
create or replace function public.levee_staff_list()
  returns table (id uuid, address text, domain text, granted_by text, granted_at timestamptz, revoked_at timestamptz, subjects text[])
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  begin
    perform public.levee_staff_platform(false);
    return query select s.id, s.address, s.domain, s.granted_by, s.granted_at, s.revoked_at, public.levee_staff_subjects(s.id, s.subject)
      from public.levee_staff s order by s.granted_at, s.id;
  end $$;
-- Whether the transaction is Levee's own staff unit: the platform's, as the system subject that matches staff.
create or replace function public.levee_staff_reader() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.staff' $$;
-- Every live grant the sign-in matches recorded first, whatever else p_subject holds: each address grant to one of
-- p_addresses (canonical) no one has taken, taken now, and each grant of an email's domain, linked now. Then the
-- oldest live grant that matched them, null when none, locked as it's read, so a revocation commits before or
-- after, never between.
create or replace function public.levee_staff_match(p_subject text, p_addresses text[]) returns uuid
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if not public.levee_staff_reader() or coalesce(p_subject, '') = '' then
      raise exception 'Staff are matched by Levee''s staff unit' using errcode = '42501';
    end if;
    update public.levee_staff s set subject = p_subject
      where s.revoked_at is null and s.subject is null and s.address = any (coalesce(p_addresses, '{}'));
    insert into public.levee_staff_link (staff, subject)
      select s.id, p_subject from public.levee_staff s
        where s.revoked_at is null
          -- The mailbox's host is after its last @: a quoted local part may hold one too.
          and s.domain = any (array(select substring(a from '@([^@]+)$') from unnest(coalesce(p_addresses, '{}')) a where position('@' in a) > 0))
      on conflict do nothing;
    select s.id into v_id from public.levee_staff s
      where s.revoked_at is null
        and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))
      order by s.granted_at, s.id limit 1 for share;
    return v_id;
  end $$;
-- Whether grant p_id is live and matched p_subject: what a staff token is held to as it's used.
create or replace function public.levee_staff_live(p_id uuid, p_subject text) returns boolean language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_staff_reader() and exists (select from public.levee_staff s
          where s.id = p_id and s.revoked_at is null
            and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))) $$;
revoke all on function public.levee_staff_platform(boolean) from public;
revoke all on function public.levee_staff_reader() from public;
revoke all on function public.levee_staff_subjects(uuid, text) from public;
revoke all on function public.levee_staff_grant(uuid, text, text) from public;
revoke all on function public.levee_staff_revoke(uuid) from public;
revoke all on function public.levee_staff_list() from public;
revoke all on function public.levee_staff_match(text, text[]) from public;
revoke all on function public.levee_staff_live(uuid, text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_staff_grant(uuid, text, text), public.levee_staff_revoke(uuid), public.levee_staff_list(), public.levee_staff_match(text, text[]), public.levee_staff_live(uuid, text) to %I', public.levee_runtime());
  end if;
end $levee$;
create or replace function public.levee_aggregate_key(p_row jsonb, p_columns text[]) returns text language sql immutable
  as $$ select string_agg(p_row ->> c, chr(31) order by o) from unnest(p_columns) with ordinality u(c, o) $$;
create or replace function public.levee_aggregate_root_written() returns trigger language plpgsql set search_path = public, pg_temp
  as $$
  declare v_named text := nullif(current_setting('levee.aggregate', true), '');
  declare v_old text;
  declare v_new text;
  declare v_version text;
  declare v_where text;
  begin
    if v_named is null then
      return case when tg_op = 'DELETE' then old else new end;
    end if;
    if tg_op = 'INSERT' then
      raise exception 'A versioned operation inserted a row of %, a new aggregate its caller''s version doesn''t cover.', tg_table_name
        using errcode = 'LVA02',
          hint = 'Fix: an IVersionedOperation changes the one root it names; one that creates is an operation of its own.';
    end if;
    v_old := tg_relid::oid::text || '/' || public.levee_aggregate_key(to_jsonb(old), tg_argv);
    v_new := case when tg_op = 'UPDATE' then tg_relid::oid::text || '/' || public.levee_aggregate_key(to_jsonb(new), tg_argv) else v_old end;
    if v_old <> v_named or v_new <> v_named then
      raise exception 'A versioned operation wrote a row of % besides the one aggregate its caller''s version covers.', tg_table_name
        using errcode = 'LVA02',
          hint = 'Fix: an IVersionedOperation changes the one root it names; what follows in another aggregate is an operation of its own, enqueued as a job in this one.';
    end if;
    if coalesce(current_setting('levee.aggregate_held', true), '') <> 'on' then
      select string_agg(format('t.%1$I = ($1).%1$I', c), ' and ') into v_where from unnest(tg_argv) c;
      execute format('select t.xmin::text from %s t where %s', tg_relid::regclass, v_where) into v_version using old;
      if v_version is distinct from current_setting('levee.expected', true) then
        raise exception '% changed since the operation''s caller read it.', tg_table_name using errcode = 'LVA01';
      end if;
      perform set_config('levee.aggregate_held', 'on', true);
    end if;
    return case when tg_op = 'DELETE' then old else new end;
  end $$;
create or replace function public.levee_aggregate_part_written() returns trigger language plpgsql set search_path = public, pg_temp
  as $$
  declare v_root regclass := tg_argv[0]::regclass;
  declare v_root_key text := tg_argv[1];
  declare v_parent text := tg_argv[2];
  declare v_own text := tg_argv[3];
  declare v_touch text := tg_argv[4];
  declare v_saving text := coalesce(current_setting('levee.saving', true), '');
  declare v_moved boolean;
  declare v_keys text[];
  declare v_type text;
  declare v_there bigint;
  declare v_touched bigint;
  begin
    if tg_op = 'UPDATE' then
      -- A row's key changed too reads as one row gone and another come: a child's key is kept as written.
      execute format('select exists (select 1 from old_rows o left join new_rows n on o.%1$I = n.%1$I where n.%1$I is null or o.%2$I is distinct from n.%2$I)',
        v_own, v_parent) into v_moved;
      if v_moved then
        raise exception 'A row of % was moved from one % to another, or given another key, which no one root''s version covers.', tg_table_name, v_root
          using errcode = 'LVA02',
            hint = 'Fix: remove it from the root it''s in (which deletes it) and add a new one to the other, each through the root''s own method.';
      end if;
    end if;
    execute format('select array_agg(distinct r.k) from (%s) r(k) where r.k is not null',
      case tg_op when 'INSERT' then format('select %I::text from new_rows', v_parent)
                 when 'DELETE' then format('select %I::text from old_rows', v_parent)
                 else format('select %1$I::text from new_rows union all select %1$I::text from old_rows', v_parent) end)
      into v_keys;
    select array_agg(k) into v_keys from unnest(v_keys) k where position(',' || v_root::oid::text || '/' || k || ',' in v_saving) = 0;
    if v_keys is null then
      return null;
    end if;
    select format_type(a.atttypid, a.atttypmod) into v_type from pg_catalog.pg_attribute a where a.attrelid = v_root and a.attname = v_root_key;
    execute format('select count(*) from %s where %I = any($1::%s[])', v_root, v_root_key, v_type) into v_there using v_keys;
    execute format('with t as (update %s set %I = %I where %I = any($1::%s[]) returning 1) select count(*) from t', v_root, v_touch, v_touch, v_root_key, v_type)
      into v_touched using v_keys;
    if v_touched < v_there then
      raise exception 'A row of % changed, but the write of its root in % was dropped, so the aggregate''s version didn''t move.', tg_table_name, v_root
        using errcode = 'LVA02',
          hint = 'Fix: drop the trigger that drops the root''s write, or have it pass on an update of ' || v_touch || '.';
    end if;
    return null;
  end $$;
create or replace function public.levee_keys_exact() returns integer language plpgsql volatile
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
  declare v record;
  declare v_moved integer := 0;
  declare v_key text;
  declare v_owner text;
  declare v_rest text;
  declare v_cast text;
  declare v_source record;
  declare v_stale bigint;
  declare v_was text := current_setting('levee.platform', true);
  declare v_membered text := current_setting('levee.membered', true);
  begin
    for v in
      select p.polrelid::regclass::text as relation, p.polname::text as name, p.polcmd,
        pg_catalog.pg_get_expr(p.polqual, p.polrelid) as qual, pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as checked,
        a.attname::text as column_name, pg_catalog.quote_ident(a.attname) as printed, pg_catalog.format_type(a.atttypid, a.atttypmod) as type,
        a.atttypid in ('text'::regtype, 'character varying'::regtype) as spelled, a.atttypid = 'character varying'::regtype as varying,
        a.atttypid = 'uuid'::regtype as guid, a.atttypid in ('smallint'::regtype, 'integer'::regtype, 'bigint'::regtype) as whole,
        a.atttypid in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) as keyed
      from pg_catalog.pg_policy p
      join pg_catalog.pg_attribute a on a.attrelid = p.polrelid
        and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass
          and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
      where p.polname in ('levee_scope', 'levee_partition_read', 'levee_parent_read') and p.polpermissive and p.polroles = '{0}'::oid[]
        and p.polcmd = case p.polname when 'levee_scope' then '*' else 'r' end
        and p.polrelid not in (select r from unnest(array['public.levee_audit', 'public.levee_audit_aggregate', 'public.levee_audit_part']) t, pg_catalog.to_regclass(t) r where r is not null)
        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
        and array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
              and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
          = array(select f from unnest(array['public.levee_platform()'::regprocedure::oid,
              case when p.polname = 'levee_parent_read' then 'public.levee_parent()' else 'public.levee_scope()' end::regprocedure::oid]) f order by 1)
    loop
      v_key := case when v.name = 'levee_parent_read' then $k$NULLIF(( SELECT levee_parent() AS levee_parent), ''::text)$k$
        when v.qual like '%split\_part(%' then $k$NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text)$k$
        else $k$NULLIF(levee_scope(), ''::text)$k$ end;
      -- A column of no key's type is no key in one spelling: left for the start to name the type it moves to.
      continue when v.checked is distinct from case when v.polcmd = '*' then v.qual end
        or (v.name = 'levee_partition_read' and v_key not like '%split\_part(%') or not v.keyed;
      -- What an earlier installer printed for this column, at this level, and nothing else: a text column as it is, a
      -- varchar's read as text, either equal to the key or to the key cast to varchar and read back as text; a uuid as
      -- it is, equal to the key cast to uuid; an integer as it is, equal to the key cast to any of the integers, which
      -- the installer took apart from the column's type and Postgres's own cross-integer equality compared; and
      -- 0.14.0's declared Guid, its uuid read as text, equal to the whole scope's key.
      v_owner := case when v.varying then '(' || v.printed || ')::text' else v.printed end;
      v_rest := case when starts_with(v.qual, '(levee_platform() OR (' || v_owner || ' = ') and right(v.qual, 2) = '))'
        then left(substr(v.qual, length('(levee_platform() OR (' || v_owner || ' = ') + 1), -2) end;
      if v.spelled then
        v_cast := case when starts_with(v_rest, '((' || v_key || ')::') and right(v_rest, 7) = ')::text'
          then left(substr(v_rest, length('((' || v_key || ')::') + 1), -7) end;
        continue when v_rest is null or (v_rest <> v_key and coalesce(v_cast, '') !~ '^character varying(\([0-9]+\))?$');
      elsif v.guid and v.name = 'levee_scope' and v.qual = '(levee_platform() OR ((' || v.printed || ')::text = ' || $k$NULLIF(levee_scope(), ''::text)$k$ || '))' then
        null;
      elsif v.whole then
        continue when v_rest is null or v_rest not in ('(' || v_key || ')::smallint', '(' || v_key || ')::integer', '(' || v_key || ')::bigint');
      else
        continue when v_rest is distinct from '(' || v_key || ')::' || v.type;
      end if;
      if v.name = 'levee_parent_read' then
        execute format('alter policy %1$I on %2$s using (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif((select public.levee_parent()), '''') collate pg_catalog."C")', v.name, v.relation, v.column_name);
      elsif v_key like '%split\_part(%' and v.name = 'levee_partition_read' then
        execute format('alter policy %1$I on %2$s using (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), '':'', 1), '''') collate pg_catalog."C")', v.name, v.relation, v.column_name);
      elsif v_key like '%split\_part(%' then
        execute format('alter policy %1$I on %2$s using (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), '':'', 1), '''') collate pg_catalog."C") with check (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), '':'', 1), '''') collate pg_catalog."C")', v.name, v.relation, v.column_name);
      else
        execute format('alter policy %1$I on %2$s using (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif(public.levee_scope(), '''') collate pg_catalog."C") with check (public.levee_platform() or (%3$I)::text operator(pg_catalog.=) nullif(public.levee_scope(), '''') collate pg_catalog."C")', v.name, v.relation, v.column_name);
      end if;
      v_moved := v_moved + 1;
    end loop;
    -- The mapping as the table naming each partition's parent spells both, byte for byte: a spelling only a
    -- collation took as the same (a case-only rename) is mapped again.
    select s.relation, s.partition_column, s.parent_column into v_source from public.levee_scope_parents_source s;
    if v_source.relation is not null then
      -- The whole table, past its policy: a migration's session a member's settings linger in would read part of it.
      perform set_config('levee.platform', 'on', true);
      perform set_config('levee.membered', 'off', true);
      execute format('select count(*) from ((select %1$I::text collate "C" as p, %2$I::text collate "C" as g from %3$s '
        || 'except select partition collate "C", parent collate "C" from public.levee_scope_parent) '
        || 'union all (select partition collate "C", parent collate "C" from public.levee_scope_parent '
        || 'except select %1$I::text collate "C", %2$I::text collate "C" from %3$s)) d',
        v_source.partition_column, v_source.parent_column, v_source.relation) into v_stale;
      if v_stale > 0 then
        delete from public.levee_scope_parent;
        execute format('insert into public.levee_scope_parent (partition, parent) select %1$I::text, %2$I::text from %3$s',
          v_source.partition_column, v_source.parent_column, v_source.relation);
        delete from public.levee_partition_claim c where c.kind = 'route'
          and not exists (select 1 from public.levee_scope_parent m where m.partition = c.partition and m.parent = c.parent);
        v_moved := v_moved + 1;
      end if;
      perform set_config('levee.platform', coalesce(v_was, ''), true);
      perform set_config('levee.membered', coalesce(v_membered, ''), true);
    end if;
    return v_moved;
  end $$;
revoke all on function public.levee_keys_exact() from public;
do $levee$
begin
  if public.levee_keys_exact() > 0 then
    perform public.levee_read_generation_count('');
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
