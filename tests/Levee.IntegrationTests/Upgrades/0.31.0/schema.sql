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
  declared_roles text[] not null,
  tenant_roles uuid[] not null default '{}',
  granted_at timestamptz not null default now(),
  primary key (partition, subject),
  constraint levee_membership_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null)
);
alter table public.levee_membership add column if not exists tenant_roles uuid[] not null default '{}';
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('public.levee_membership') and a.attname = 'role' and not a.attisdropped) then
    alter table public.levee_membership add column declared_roles text[];
    update public.levee_membership set declared_roles = array[role];
    alter table public.levee_membership alter column declared_roles set not null;
    alter table public.levee_membership drop column role;
    alter table public.levee_membership add constraint levee_membership_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null);
  end if;
end $levee$;
create index if not exists levee_membership_subject on public.levee_membership (subject);
revoke all on table public.levee_membership from public;
create table if not exists public.levee_tenant_role (
  id uuid primary key,
  parent text check (parent <> ''),
  partition text check (partition <> ''),
  name text not null check (btrim(name) <> '' and length(name) <= 100),
  access text[] not null check (cardinality(access) > 0 and array_position(access, null) is null and array_position(access, '') is null),
  defined_at timestamptz not null default now(),
  constraint levee_tenant_role_home check (num_nonnulls(parent, partition) = 1)
);
create unique index if not exists levee_tenant_role_parent_name on public.levee_tenant_role (parent, name) where parent is not null;
create unique index if not exists levee_tenant_role_partition_name on public.levee_tenant_role (partition, name) where partition is not null;
alter table public.levee_tenant_role enable row level security;
revoke all on table public.levee_tenant_role from public;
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
-- 0.25.0's shapes, a set of roles where one was: each dropped while it's still the one before, so the next makes it anew.
drop function if exists public.levee_membership_pin();
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_membership_list()')) = 'TABLE(subject text, role text)' then
    execute 'drop function public.levee_membership_list()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_membership_mine()')) = 'TABLE(partition text, role text)' then
    execute 'drop function public.levee_membership_mine()';
  end if;
end $levee$;
drop function if exists public.levee_membership_grant(text, text, text);
-- The members of the transaction's partition.
create or replace function public.levee_tenant_roles_here(p_partition text, p_ids uuid[]) returns uuid[] language plpgsql stable
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(cardinality(p_ids), 0) = 0 then
      return '{}';
    end if;
    return array(select r.id from public.levee_tenant_role r where r.id = any (p_ids)
      and (r.partition = p_partition or r.parent = (select p.parent from public.levee_scope_parent p where p.partition = p_partition))
      order by r.id);
  end $$;
create or replace function public.levee_tenant_roles_at(p_parent text, p_ids uuid[]) returns uuid[] language plpgsql stable
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(cardinality(p_ids), 0) = 0 then
      return '{}';
    end if;
    return array(select r.id from public.levee_tenant_role r where r.id = any (p_ids) and r.parent = p_parent order by r.id);
  end $$;
-- Whether every one of p_ids is a role granting at p_partition (homed there or at its parent, the mapping's row held for
-- share) or, p_partition null, at p_parent, each role's row held for share, so an edit, a removal or a move waits for
-- this transaction.
create or replace function public.levee_tenant_roles_hold(p_partition text, p_parent text, p_ids uuid[]) returns boolean language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_parent text := p_parent;
  declare v_held integer;
  begin
    if coalesce(cardinality(p_ids), 0) = 0 then
      return true;
    end if;
    if p_partition is not null then
      select p.parent into v_parent from public.levee_scope_parent p where p.partition = p_partition for share;
    end if;
    select count(*) into v_held from (select r.id from public.levee_tenant_role r
      where r.id = any (p_ids) and ((p_partition is not null and r.partition = p_partition) or r.parent = v_parent) for share) h;
    return v_held = cardinality(p_ids);
  end $$;
revoke all on function public.levee_tenant_roles_here(text, uuid[]) from public;
revoke all on function public.levee_tenant_roles_at(text, uuid[]) from public;
revoke all on function public.levee_tenant_roles_hold(text, text, uuid[]) from public;
create or replace function public.levee_membership_list() returns table (subject text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select m.subject, m.declared_roles, public.levee_tenant_roles_here(m.partition, m.tenant_roles) from public.levee_membership m
        where not public.levee_platform() and public.levee_scope() <> ''
          and m.partition = split_part(public.levee_scope(), ':', 1)
        order by m.subject $$;
-- The calling member's own partitions: only in a member's transaction, only its own subject's rows.
create or replace function public.levee_membership_mine() returns table (partition text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select m.partition, m.declared_roles, public.levee_tenant_roles_here(m.partition, m.tenant_roles) from public.levee_membership m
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
create or replace function public.levee_roles(p_roles text[], p_tenant uuid[]) returns text[] language plpgsql immutable
  set search_path = public, pg_temp
  as $$
  begin
    if p_roles is null or p_tenant is null or cardinality(p_roles) + cardinality(p_tenant) = 0
      or array_position(p_roles, null) is not null or array_position(p_roles, '') is not null or array_position(p_tenant, null) is not null then
      raise exception 'A membership holds at least one role, none blank' using errcode = '22023';
    end if;
    return array(select distinct r from unnest(p_roles) r order by r);
  end $$;
create or replace function public.levee_tenant_ids(p_tenant uuid[]) returns uuid[] language sql immutable
  set search_path = public, pg_temp
  as $$ select array(select distinct t from unnest(p_tenant) t order by t) $$;
revoke all on function public.levee_roles(text[], uuid[]) from public;
revoke all on function public.levee_tenant_ids(uuid[]) from public;
-- p_subject a member of the transaction's partition holding p_roles and p_tenant, the whole set in place of any they held,
-- after the partition's turn, leaving it a holder of p_top, its own or through its parent. Each tenant role is one homed
-- at the partition or at its parent, held from change until this commits.
create or replace function public.levee_membership_grant(p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_partition();
  declare v_roles text[] := public.levee_roles(p_roles, p_tenant);
  declare v_tenant uuid[] := public.levee_tenant_ids(p_tenant);
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and its roles' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    if not public.levee_tenant_roles_hold(v_partition, null, v_tenant) then
      raise exception 'A role granted in % isn''t one defined there or at its parent', v_partition using errcode = 'LV011';
    end if;
    insert into public.levee_membership as m (partition, subject, declared_roles, tenant_roles) values (v_partition, p_subject, v_roles, v_tenant)
      on conflict (partition, subject) do update set declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles,
        granted_at = case when m.declared_roles = excluded.declared_roles and m.tenant_roles = excluded.tenant_roles then m.granted_at else now() end;
    if not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;
-- p_subject no longer a member of the transaction's partition: false when it wasn't one.
create or replace function public.levee_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_partition();
  declare v_was text[];
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    delete from public.levee_membership m where m.partition = v_partition and m.subject = p_subject returning m.declared_roles into v_was;
    if p_top = any (v_was) and not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;
revoke all on function public.levee_membership_list() from public;
revoke all on function public.levee_membership_mine() from public;
revoke all on function public.levee_membership_partition() from public;
revoke all on function public.levee_membership_turn(text) from public;
revoke all on function public.levee_membership_grant(text, text[], uuid[], text) from public;
revoke all on function public.levee_membership_revoke(text, text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_list(), public.levee_membership_mine(), public.levee_membership_grant(text, text[], uuid[], text), public.levee_membership_revoke(text, text) to %I', public.levee_runtime());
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
-- The parent a member's transaction at its level is pinned to, their membership there pinned it, a read's or a write's;
-- null for every other, a caller held to the parent by its credentials and a partition's member included: what the
-- audit's own records at a parent are read by (0.18.0). Settings alone, as levee_parent_level() reads them.
create or replace function public.levee_parent_member_read() returns text language sql stable security invoker
  set search_path = public, pg_temp
  as $$ select case when not public.levee_platform()
      and coalesce(current_setting('levee.membered', true), '') = 'on'
      and coalesce(current_setting('levee.scope', true), '') = ''
      and length(coalesce(current_setting('levee.parent_member', true), '')) > 1
      and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
    then substr(current_setting('levee.parent_member', true), 2) end $$;
-- The parent whose own rows a member's write at its level writes (0.18.0): their membership there pinned it, the unit
-- of work declared the write a member's (levee.parent_write, which no earlier Host sets) and it joins no one (an
-- invitee's acceptance is no role's grant). The raw scope, never levee_scope(), which reads '' for a partition's
-- member nothing pinned. Null for every other transaction, the platform's included: its own predicate admits it.
-- Settings alone, as levee_parent_level() reads them, so every role a policy that calls it holds may.
create or replace function public.levee_parent_writer() returns text language sql stable security invoker
  set search_path = public, pg_temp
  as $$ select case when not public.levee_platform()
      and coalesce(current_setting('levee.membered', true), '') = 'on'
      and coalesce(current_setting('levee.scope', true), '') = ''
      and coalesce(current_setting('levee.joining', true), '') = ''
      and coalesce(current_setting('levee.parent_write', true), '') = 'on'
      and current_setting('transaction_read_only') = 'off'
      and length(coalesce(current_setting('levee.parent_member', true), '')) > 1
      and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
    then substr(current_setting('levee.parent_member', true), 2) end $$;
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
-- Whether p_policy is the member-write policy EnableScopeParentWrites makes on p_column: for every command, its check
-- its using, depending on that one column and Levee's two functions alone, printed as the installer writes it, each
-- call as it is or read once a statement. A policy is held by what it says, not by its name.
create or replace function public.levee_parent_member_write_held(p_policy oid, p_column name) returns boolean language sql stable security definer
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
    with policy as (
      select p.oid, p.polrelid, p.polcmd, p.polpermissive, p.polroles,
        replace(pg_catalog.pg_get_expr(p.polqual, p.polrelid), 'public.levee_', 'levee_') as qual,
        replace(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), 'public.levee_', 'levee_') as checked
      from pg_catalog.pg_policy p where p.oid = p_policy and p.polname = 'levee_parent_member_write'),
    owner as (
      select case when a.atttypid = 'text'::regtype then pg_catalog.quote_ident(a.attname::text)
        else '(' || pg_catalog.quote_ident(a.attname::text) || ')::text' end as printed, a.attnum
      from policy x join pg_catalog.pg_attribute a on a.attrelid = x.polrelid and a.attname = p_column)
    select exists (select 1 from policy x cross join owner o
      where x.polcmd = '*' and x.polpermissive and x.polroles = '{0}'::oid[] and x.checked = x.qual
        and x.qual in (
          '(levee_platform() OR (' || o.printed || ' = (NULLIF(( SELECT levee_parent_writer() AS levee_parent_writer), ''''::text) COLLATE "C")))',
          '(( SELECT levee_platform() AS levee_platform) OR (' || o.printed || ' = (( SELECT NULLIF(levee_parent_writer(), ''''::text) AS "nullif") COLLATE "C")))')
        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = x.oid
          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass
              and d.refobjid in (to_regprocedure('public.levee_platform()'), to_regprocedure('public.levee_parent_writer()'))
            or d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = x.polrelid and d.refobjsubid in (0, o.attnum)))
        and exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = x.oid
          and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = x.polrelid and d.refobjsubid = o.attnum))
  $$;
-- What lets a partition write the table naming its parent: a permissive policy that admits a write to anyone but the
-- platform, or no forced row-level security at all. A member's write at the parent's level is held by its parent
-- column, p_parent_column, and makes, moves and removes no partition, which the table's triggers refuse: only where
-- every write fires them, so never on a table whose partitions or inheriting tables are written apart.
create or replace function public.levee_scope_parents_unheld(p_source regclass, p_parent_column name) returns setof text language sql stable security definer
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
    select p_source::text || ': not held by forced row-level security, so a partition could write its own parent'
    from pg_catalog.pg_class c
    where c.oid = p_source and not (c.relrowsecurity and c.relforcerowsecurity
      and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source))
    union all
    select p_source::text || ': its policy ' || p.polname || ' admits a write to more than the platform, so a partition could write its own parent'
    from pg_catalog.pg_policy p
    where p.polrelid = p_source and p.polpermissive and p.polcmd <> 'r'
      and not public.levee_parent_member_write_held(p.oid, p_parent_column)
      and (coalesce(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), pg_catalog.pg_get_expr(p.polqual, p.polrelid), '')
             not in ('public.levee_platform()', '( SELECT public.levee_platform() AS levee_platform)', 'levee_platform()', '( SELECT levee_platform() AS levee_platform)')
        or coalesce(pg_catalog.pg_get_expr(p.polqual, p.polrelid), 'public.levee_platform()')
             not in ('public.levee_platform()', '( SELECT public.levee_platform() AS levee_platform)', 'levee_platform()', '( SELECT levee_platform() AS levee_platform)'))
    union all
    select p_source::text || ': its members write it at the parent''s level, and it''s partitioned or inherits, and a write through another of its tables fires none of its triggers'
    from pg_catalog.pg_class c
    where c.oid = p_source
      and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source and p.polname = 'levee_parent_member_write')
      and (c.relkind = 'p' or exists (select 1 from pg_catalog.pg_inherits i where i.inhparent = p_source or i.inhrelid = p_source))
  $$;
-- By the parent column the table is declared with; before it's declared, by none, so only the platform may write it.
create or replace function public.levee_scope_parents_unheld(p_source regclass) returns setof text language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_scope_parents_unheld(p_source,
        (select s.parent_column from public.levee_scope_parents_source s where s.relation = p_source)) $$;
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
    -- Each as its installer makes it: after the statement, for its one event, with no condition, its transition tables named.
    select s.relation::text || ': its trigger ' || t.name || ' is missing, disabled, fires on a replica alone, runs another function, or isn''t the one EnableScopeParents makes'
    from public.levee_scope_parents_source s
    cross join (values ('levee_scope_parent_insert', 4, null, 'new_rows'), ('levee_scope_parent_update', 16, 'old_rows', 'new_rows'),
      ('levee_scope_parent_delete', 8, 'old_rows', null), ('levee_scope_parent_truncate', 32, null, null)) t(name, type, old, new)
    where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = s.relation and g.tgname = t.name
      and g.tgenabled in ('O', 'A') and g.tgfoid = to_regprocedure('public.levee_scope_parent_sync()')
      and g.tgtype = t.type and g.tgqual is null and g.tgoldtable is not distinct from t.old and g.tgnewtable is not distinct from t.new)
    union all
    select u from public.levee_scope_parents_source s cross join lateral public.levee_scope_parents_unheld(s.relation, s.parent_column) u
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
-- read moves on (a write of no tenant's), since what any partition's parent is may have changed. An update that
-- leaves every row's partition and parent as they were (a project renamed) maps nothing anew and locks nothing,
-- so a partition's write that holds its mapping row for share never waits on it. Making, moving or removing a partition
-- is the platform's alone, a member's write at the parent's level and a cascade from one included.
create or replace function public.levee_scope_parent_sync() returns trigger language plpgsql security definer
  set search_path = public, pg_temp
  as $$
  declare s record;
  declare v_touched text[];
  declare v_partitions text[];
  declare v_parents text[];
  declare v_empty text;
  declare v_moved boolean;
  declare v_rows boolean;
  declare v_was text := current_setting('levee.platform', true);
  -- Read before this function makes itself the platform: the platform's write, or the table owner's own (a migration).
  declare v_platform boolean := public.levee_platform()
    or pg_catalog.pg_has_role(session_user, (select c.relowner from pg_catalog.pg_class c where c.oid = tg_relid), 'MEMBER');
  begin
    select * into s from public.levee_scope_parents_source;
    if s is null or s.relation <> tg_relid then
      return null;
    end if;
    if tg_op = 'UPDATE' then
      execute format('select exists (select %1$I::text collate "C", %2$I::text collate "C" from old_rows except select %1$I::text collate "C", %2$I::text collate "C" from new_rows) '
          || 'or exists (select %1$I::text collate "C", %2$I::text collate "C" from new_rows except select %1$I::text collate "C", %2$I::text collate "C" from old_rows)',
        s.partition_column, s.parent_column) into v_moved;
      if not v_moved then
        execute 'select exists (select 1 from new_rows)' into v_rows;
        if v_rows and to_regprocedure('public.levee_read_generation_count(text)') is not null then
          perform public.levee_read_generation_count('');
        end if;
        return null;
      end if;
    elsif tg_op <> 'TRUNCATE' then
      -- Each transition table read by a statement of its own, as every one here is: one trigger's has no other's.
      execute format('select exists (select 1 from %s)', case tg_op when 'INSERT' then 'new_rows' else 'old_rows' end) into v_rows;
      if not v_rows then
        return null;
      end if;
    end if;
    if not v_platform then
      raise exception 'A write that isn''t the platform''s made, moved or removed a partition in %', tg_relid::regclass
        using errcode = 'LVP01';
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
revoke all on function public.levee_scope_parents_unheld(regclass, name) from public;
revoke all on function public.levee_parent_member_write_held(oid, name) from public;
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
create or replace function public.levee_holder() returns text language sql stable
  as $$ select coalesce(current_setting('levee.holder', true), '') $$;
create or replace function public.levee_holders_any() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.holders', true), '') = 'any' $$;
-- What the ledgers' keys hold of a holder (0.17.1): its bytes as the database keeps them while under 32 of them, its
-- SHA-256 from 32 on, so an unheld or short-held key 0.17.0 kept takes the room it took, and a long holder fits; the
-- two never meet, their lengths differing.
create or replace function public.levee_holder_key(p_holder text) returns bytea language sql stable
  as $$ select case when octet_length(b) < 32 then b else sha256(b) end from (select convert_to(p_holder, pg_catalog.getdatabaseencoding())) h(b) $$;
create or replace function public.levee_holder_key() returns trigger language plpgsql set search_path = public, pg_temp
  as $$ begin new.holder_key := public.levee_holder_key(new.holder); return new; end $$;
revoke all on function public.levee_holder_key(text), public.levee_holder_key() from public;
do $levee$
begin
  execute 'revoke all on function public.levee_holder(), public.levee_holders_any() from public';
  if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
             where p.oid in ('public.levee_holder()'::regprocedure, 'public.levee_holders_any()'::regprocedure)
               and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
    raise exception 'PUBLIC may still run public.levee_holder() or public.levee_holders_any(), which every holder''s policy reads'
      using hint = 'Fix: as the role that granted it, revoke execute on function public.levee_holder(), public.levee_holders_any() from public; as their owner, run this again.';
  end if;
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_holder(), public.levee_holders_any() to %I', public.levee_runtime());
  end if;
end $levee$;
create or replace function public.levee_ledger_key(p_1 text, p_2 text, p_3 text, p_4 text, p_5 text) returns bytea language sql stable
  as $$ select sha256(string_agg(case when p is null then decode('00', 'hex') else decode('01', 'hex') || sha256(convert_to(p, pg_catalog.getdatabaseencoding())) end, ''::bytea order by n))
        from (values (1, p_1), (2, p_2), (3, p_3), (4, p_4), (5, p_5)) u(n, p) $$;
create or replace function public.levee_ledger_taken(p_other boolean, p_message text) returns boolean language plpgsql
  as $$ begin if p_other then raise exception '%', p_message; end if; return false; end $$;
revoke all on function public.levee_ledger_key(text, text, text, text, text), public.levee_ledger_taken(boolean, text) from public;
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
-- The holder the claim's transaction held (0.17.0), part of the key: one holder's answer is never another's. A key
-- claimed before is held by none, and so replays to the caller holding none that claimed it.
alter table public.levee_idempotency add column if not exists holder text not null default '';
-- Whether it reached every holder's rows (Holders.Any), so an answer isn't replayed to a retry reaching only its own.
alter table public.levee_idempotency add column if not exists every_holder boolean not null default false;
create or replace function public.levee_idempotency_ledger_key() returns trigger language plpgsql set search_path = public, pg_temp
  as $$ begin new.ledger_key := public.levee_ledger_key(new.scope::text, new.subject::text, new.operation::text, new.key::text, new.holder::text); return new; end $$;
revoke all on function public.levee_idempotency_ledger_key() from public;
do $levee$
begin
  alter table public.levee_idempotency add column if not exists holder_key bytea, add column if not exists ledger_key bytea;
  if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = 'public.levee_idempotency'::regclass and t.tgname = 'levee_idempotency_holder_key') then
    create trigger levee_idempotency_holder_key before insert or update of holder, holder_key on public.levee_idempotency
      for each row execute function public.levee_holder_key();
  end if;
  if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = 'public.levee_idempotency'::regclass and t.tgname = 'levee_idempotency_ledger_key') then
    create trigger levee_idempotency_ledger_key before insert or update of scope, subject, operation, key, holder, ledger_key on public.levee_idempotency
      for each row execute function public.levee_idempotency_ledger_key();
  end if;
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_idempotency'::regclass and a.attname in ('holder_key', 'ledger_key') and not a.attnotnull) then
    alter table public.levee_idempotency no force row level security;
    -- The holder, named in both triggers' columns, so each computes its key once a row as it fires.
    update public.levee_idempotency set holder = holder where holder_key is null or ledger_key is null;
    alter table public.levee_idempotency alter column holder_key set not null, alter column ledger_key set not null, force row level security;
  end if;
end $levee$;
-- Keyed by the whole key's ledger_key alone (0.17.2): an earlier key, the holder's whole (0.17.0) or its holder_key
-- (0.17.1), is replaced by it at once, never by another between them.
do $levee$
declare v_key name;
begin
  select c.conname into v_key from pg_catalog.pg_constraint c
    where c.conrelid = 'public.levee_idempotency'::regclass and c.contype = 'p'
      and c.conkey <> array[(select a.attnum from pg_catalog.pg_attribute a where a.attrelid = c.conrelid and a.attname = 'ledger_key')];
  if v_key is not null then
    execute format('alter table public.levee_idempotency drop constraint %I, add primary key (ledger_key)', v_key);
  end if;
end $levee$;
alter table public.levee_idempotency enable row level security;
alter table public.levee_idempotency force row level security;
drop policy if exists levee_idempotency_scope on public.levee_idempotency;
create policy levee_idempotency_scope on public.levee_idempotency
  using ((select public.levee_platform()) or scope = (select public.levee_scope()))
  with check (scope = (select public.levee_scope()));
-- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
-- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
-- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
-- result that may not be replayed (its contract declares a secret, or it was kept under another parent or another reach of holders) isn't read, whatever was kept.
drop function if exists public.levee_idempotency_claim(text, text, text, bytea);
create or replace function public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_scope();
  declare v_holder text := public.levee_holder();
  declare v_ledger_key bytea := public.levee_ledger_key(v_scope, p_subject, p_operation, p_key, v_holder);
  declare r record;
  begin
    loop
      delete from public.levee_idempotency i
        where i.ledger_key = v_ledger_key and i.scope = v_scope and i.holder = v_holder and i.subject = p_subject and i.operation = p_operation and i.key = p_key
          and i.expires_at <= clock_timestamp();
      -- Until it commits it holds no lifetime: one counts from when its result is kept.
      insert into public.levee_idempotency (scope, holder, subject, operation, key, input_hash, expires_at, parent, every_holder)
        values (v_scope, v_holder, p_subject, p_operation, p_key, p_hash, 'infinity', public.levee_parent(), public.levee_holders_any())
        on conflict do nothing;
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
      -- One read of the row: its result only when it may be replayed. Another key's row under this one's ledger_key
      -- (two keys of one SHA-256) isn't read, so the insert below refuses it.
      select i.input_hash, case when p_replayable and i.parent is not distinct from public.levee_parent()
        and i.every_holder = public.levee_holders_any() then i.result end as result
        into r from public.levee_idempotency i
        where i.ledger_key = v_ledger_key and i.scope = v_scope and i.holder = v_holder and i.subject = p_subject and i.operation = p_operation and i.key = p_key;
      if found then
        return case when r.input_hash <> p_hash then jsonb_build_object('state', 'mismatch')
                    when r.result is null then jsonb_build_object('state', 'replayed')
                    else jsonb_build_object('state', 'kept', 'result', r.result) end;
      end if;
      -- Neither inserted nor read: gone since (swept, or rolled back), so claimed again, or another key's, refused.
      insert into public.levee_idempotency as i (scope, holder, subject, operation, key, input_hash, expires_at, parent, every_holder)
        values (v_scope, v_holder, p_subject, p_operation, p_key, p_hash, 'infinity', public.levee_parent(), public.levee_holders_any())
        on conflict (ledger_key) do update set ledger_key = excluded.ledger_key
          where public.levee_ledger_taken((i.scope, i.holder, i.subject, i.operation, i.key) is distinct from (excluded.scope, excluded.holder, excluded.subject, excluded.operation, excluded.key),
            format('Idempotency key %s is held under another key with the same ledger key', p_key));
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
    end loop;
  end $$;
-- The result the claimed key's request commits with, as the wire wrote it (text, so what jsonb refuses, a \u0000,
-- is kept too), null when it isn't kept (it carries a secret, shown once); and the key's lifetime from now, the
-- last thing before its commit. Without one, a process's step's: held until the process releases it.
create or replace function public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ update public.levee_idempotency set result = p_result, expires_at = clock_timestamp() + p_lifetime
        where ledger_key = public.levee_ledger_key(public.levee_scope(), p_subject, p_operation, p_key, public.levee_holder())
          and scope = public.levee_scope() and holder = public.levee_holder() and subject = p_subject and operation = p_operation and key = p_key $$;
create or replace function public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ update public.levee_idempotency set result = p_result, expires_at = 'infinity'
        where ledger_key = public.levee_ledger_key(public.levee_scope(), p_subject, p_operation, p_key, public.levee_holder())
          and scope = public.levee_scope() and holder = public.levee_holder() and subject = p_subject and operation = p_operation and key = p_key $$;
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
    -- Consents no one decided on, and attempts, past their lifetime (0.21.0).
    if public.levee_platform() and to_regprocedure('public.levee_oauth_sweep()') is not null then
      perform public.levee_oauth_sweep();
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
-- Read as any isolated table is, and a member's write at a parent's level by that parent's members there. Added to
-- with the transaction's own scope, or none for an unscoped operation's record, which no tenant reads: forced, so the
-- writer function's owner is held to it too. The parent a member's write at its level changed (0.10.0), from the pin
-- alone, never the input: its scope is no one's.
alter table public.levee_audit add column if not exists parent text;
drop policy if exists levee_scope on public.levee_audit;
create policy levee_scope on public.levee_audit for select
  using ((select public.levee_platform()) or scope = (select nullif(public.levee_scope(), ''))
    or (scope is null and parent = (select public.levee_parent_member_read())));
drop policy if exists levee_audit_insert on public.levee_audit;
create policy levee_audit_insert on public.levee_audit for insert
  with check ((select public.levee_platform()) or scope is not distinct from (select nullif(public.levee_scope(), '')));
create table if not exists public.levee_audit_aggregate (
  audit_id uuid not null references public.levee_audit (id),
  scope text,
  root_schema text not null,
  root_table text not null,
  root_id text not null,
  primary key (audit_id, root_schema, root_table, root_id)
);
-- Its record's parent (0.18.0), so a parent's members read an aggregate's history at its level.
alter table public.levee_audit_aggregate add column if not exists parent text;
create index if not exists levee_audit_aggregate_root on public.levee_audit_aggregate (root_id, root_table, root_schema);
drop trigger if exists levee_audit_aggregate_append_only on public.levee_audit_aggregate;
create trigger "levee_audit_aggregate_append_only" before update or delete on "public"."levee_audit_aggregate" for each row execute function public.levee_append_only();
alter table public.levee_audit_aggregate enable row level security;
alter table public.levee_audit_aggregate force row level security;
drop policy if exists levee_scope on public.levee_audit_aggregate;
create policy levee_scope on public.levee_audit_aggregate for select
  using ((select public.levee_platform()) or scope = (select nullif(public.levee_scope(), ''))
    or (scope is null and parent = (select public.levee_parent_member_read())));
drop policy if exists levee_audit_insert on public.levee_audit_aggregate;
create policy levee_audit_insert on public.levee_audit_aggregate for insert
  with check ((select public.levee_platform()) or scope is not distinct from (select nullif(public.levee_scope(), '')));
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
alter table public.levee_audit_part add column if not exists parent text;
create index if not exists levee_audit_part_root on public.levee_audit_part (root_id, root_table, root_schema);
drop trigger if exists levee_audit_part_append_only on public.levee_audit_part;
create trigger "levee_audit_part_append_only" before update or delete on "public"."levee_audit_part" for each row execute function public.levee_append_only();
alter table public.levee_audit_part enable row level security;
alter table public.levee_audit_part force row level security;
drop policy if exists levee_scope on public.levee_audit_part;
create policy levee_scope on public.levee_audit_part for select
  using ((select public.levee_platform()) or scope = (select nullif(public.levee_scope(), ''))
    or (scope is null and parent = (select public.levee_parent_member_read())));
drop policy if exists levee_audit_insert on public.levee_audit_part;
create policy levee_audit_insert on public.levee_audit_part for insert
  with check ((select public.levee_platform()) or scope is not distinct from (select nullif(public.levee_scope(), '')));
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
-- The holder the write held inside its scope, and whether it reached every holder's (0.17.0): its transaction's own, never the input's.
alter table public.levee_audit add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
alter table public.levee_audit add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
alter table public.levee_audit_aggregate add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
alter table public.levee_audit_aggregate add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
alter table public.levee_audit_part add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
alter table public.levee_audit_part add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
-- The stamps beyond the first five are one object (p_facts), so a stamp a later release adds is a member, not a signature.
create or replace function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb,
  p_facts jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$
    -- The name this write's own event is published under, for what the transaction does as its record lands (a
    -- module's trigger): this release's word, never kept on the record.
    select set_config('levee.audit_event', coalesce(p_facts->>'event', ''), true);
    insert into public.levee_audit (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
        ui, parent, client)
      values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
        p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui',
        nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), p_facts->>'client');
    insert into public.levee_audit_aggregate (audit_id, scope, parent, root_schema, root_table, root_id, version_from, version_to)
      select p_id, p_scope, nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), a.root_schema, a.root_table, a.root_id, a.version_from, a.version_to
      from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, version_from bigint, version_to bigint);
    insert into public.levee_audit_part (audit_id, seq, scope, parent, root_schema, root_table, root_id, part_schema, part_table, part_id, change, changes)
      select p_id, p.seq, p_scope, nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), a.root_schema, a.root_table, a.root_id, p.part_schema, p.part_table, p.part_id, p.change, p.changes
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
-- The origin of the tenant's endpoint it went to, never its path: null for every send from before, and any to a provider's own address.
alter table public.levee_billed_send add column if not exists origin text;
alter table public.levee_billed_send add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
alter table public.levee_billed_send add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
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
  using ((select public.levee_platform()) or (scope = (select public.levee_scope()) and not (select public.levee_parent_level())));
drop policy if exists levee_billed_send_insert on public.levee_billed_send;
create policy levee_billed_send_insert on public.levee_billed_send for insert
  with check (scope is not distinct from (select public.levee_billed_send_scope()));
drop policy if exists levee_billed_send_update on public.levee_billed_send;
create policy levee_billed_send_update on public.levee_billed_send for update
  using (scope is not distinct from (select public.levee_billed_send_scope()))
  with check (scope is not distinct from (select public.levee_billed_send_scope()));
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
      where id = p_id and outcome is null and scope is not distinct from public.levee_billed_send_scope()
        and coalesce(holder, '') = public.levee_holder() and every_holder = public.levee_holders_any();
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
create table if not exists public.levee_usage (
  id uuid primary key,
  at timestamptz not null,
  scope text,
  subject text not null,
  subject_kind text not null,
  operation text not null,
  entry text not null,
  meter text not null,
  unit text not null,
  quantity numeric not null check (quantity >= 0)
);
alter table public.levee_usage add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
alter table public.levee_usage add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
create index if not exists levee_usage_scope_at on public.levee_usage (scope, at);
create index if not exists levee_usage_at on public.levee_usage (at, id);
alter table public.levee_usage enable row level security;
alter table public.levee_usage force row level security;
-- Read as a billed send is: a tenant's its scope's, an unscoped operation's under '', a platform operation's under null,
-- which only the platform reads; a read at a parent's level reads none.
drop policy if exists levee_usage_read on public.levee_usage;
create policy levee_usage_read on public.levee_usage for select
  using ((select public.levee_platform()) or (scope = (select public.levee_scope()) and not (select public.levee_parent_level())));
drop policy if exists levee_usage_insert on public.levee_usage;
create policy levee_usage_insert on public.levee_usage for insert
  with check (scope is not distinct from (select public.levee_billed_send_scope()));
revoke all on table public.levee_usage from public;
-- Held to the transaction's scope whoever owns it, as a billed send's writer is. Written again under its id (a commit
-- whose answer was lost, tried again) it confirms the row is this report, or refuses: an id names one report.
create or replace function public.levee_usage_record(p_id uuid, p_scope text, p_subject text, p_subject_kind text, p_operation text,
  p_entry text, p_meter text, p_unit text, p_quantity numeric)
  returns uuid language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_id uuid;
  begin
    if p_scope is distinct from v_scope then
      raise exception 'A usage report is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    insert into public.levee_usage (id, at, scope, subject, subject_kind, operation, entry, meter, unit, quantity)
      values (p_id, now(), v_scope, p_subject, p_subject_kind, p_operation, p_entry, p_meter, p_unit, p_quantity)
      on conflict (id) do nothing
      returning id into v_id;
    if v_id is null then
      select u.id into v_id from public.levee_usage u
        where u.id = p_id and u.scope is not distinct from v_scope and u.subject = p_subject and u.subject_kind = p_subject_kind
          and u.operation = p_operation and u.entry = p_entry and u.meter = p_meter and u.unit = p_unit and u.quantity = p_quantity
          and u.holder is not distinct from nullif(current_setting('levee.holder', true), '')
          and u.every_holder = (coalesce(current_setting('levee.holders', true), '') = 'any');
      if v_id is null then
        raise exception 'Usage report % is recorded already, as another report', p_id using errcode = '42501';
      end if;
    end if;
    return v_id;
  end $$;
revoke all on function public.levee_usage_record(uuid, text, text, text, text, text, text, text, numeric) from public;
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
-- The holder whose effect it marks (0.17.0), part of its key: one holder's landed effect is never another's. A marker
-- from before holds none, as the run that made it did.
alter table public.levee_once add column if not exists holder text not null default '';
alter table public.levee_once add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
create or replace function public.levee_once_ledger_key() returns trigger language plpgsql set search_path = public, pg_temp
  as $$ begin new.ledger_key := public.levee_ledger_key(new.scope::text, new.holder::text, new.every_holder::text, new.effect::text, new.key::text); return new; end $$;
revoke all on function public.levee_once_ledger_key() from public;
do $levee$
begin
  alter table public.levee_once add column if not exists holder_key bytea, add column if not exists ledger_key bytea;
  if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = 'public.levee_once'::regclass and t.tgname = 'levee_once_holder_key') then
    create trigger levee_once_holder_key before insert or update of holder, holder_key on public.levee_once
      for each row execute function public.levee_holder_key();
  end if;
  if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = 'public.levee_once'::regclass and t.tgname = 'levee_once_ledger_key') then
    create trigger levee_once_ledger_key before insert or update of scope, holder, every_holder, effect, key, ledger_key on public.levee_once
      for each row execute function public.levee_once_ledger_key();
  end if;
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_once'::regclass and a.attname in ('holder_key', 'ledger_key') and not a.attnotnull) then
    alter table public.levee_once no force row level security;
    -- The holder, named in both triggers' columns, so each computes its key once a row as it fires.
    update public.levee_once set holder = holder where holder_key is null or ledger_key is null;
    alter table public.levee_once alter column holder_key set not null, alter column ledger_key set not null, force row level security;
  end if;
end $levee$;
-- Unique by the whole key's ledger_key alone (0.17.2), a null scope (the platform's) apart from every other, as one: an
-- earlier key, the holder's whole (0.17.0) or its holder_key (0.17.1), is replaced by it at once.
do $levee$
begin
  if not exists (select 1 from pg_catalog.pg_constraint c join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and c.conkey = array[a.attnum]
                 where c.conrelid = 'public.levee_once'::regclass and c.conname = 'levee_once_effect' and a.attname = 'ledger_key') then
    alter table public.levee_once drop constraint if exists levee_once_effect,
      add constraint levee_once_effect unique nulls not distinct (ledger_key);
  end if;
end $levee$;
create index if not exists levee_once_expires_at on public.levee_once (expires_at) where expires_at is not null;
create index if not exists levee_once_job on public.levee_once (job_table, job_id) where job_id is not null;
create index if not exists levee_once_pending on public.levee_once (at, id) where state = 'pending';
alter table public.levee_once enable row level security;
alter table public.levee_once force row level security;
-- Read as the billed sends are; written by the writers below alone, each holding itself to the transaction's scope,
-- and settled and swept by the platform alone.
drop policy if exists levee_once_read on public.levee_once;
create policy levee_once_read on public.levee_once for select
  using ((select public.levee_platform()) or (scope = (select public.levee_scope()) and not (select public.levee_parent_level())));
drop policy if exists levee_once_insert on public.levee_once;
create policy levee_once_insert on public.levee_once for insert
  with check (scope is not distinct from (select public.levee_billed_send_scope()));
drop policy if exists levee_once_update on public.levee_once;
create policy levee_once_update on public.levee_once for update
  using ((select public.levee_platform()) or scope is not distinct from (select public.levee_billed_send_scope()))
  with check ((select public.levee_platform()) or scope is not distinct from (select public.levee_billed_send_scope()));
drop policy if exists levee_once_delete on public.levee_once;
create policy levee_once_delete on public.levee_once for delete using ((select public.levee_platform()));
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
  declare v_holder text := public.levee_holder();
  declare v_ledger_key bytea := public.levee_ledger_key(v_scope, v_holder, public.levee_holders_any()::text, p_effect, p_key);
  declare v_now timestamptz := clock_timestamp();
  declare v_claim uuid := gen_random_uuid();
  declare m public.levee_once;
  begin
    if p_scope is distinct from v_scope or public.levee_parent_level() then
      raise exception 'A once marker is kept in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- Again only where the marker went between the insert and its read (swept).
    loop
      insert into public.levee_once (id, scope, holder, every_holder, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
        values (gen_random_uuid(), v_scope, v_holder, public.levee_holders_any(), p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
        on conflict on constraint levee_once_effect do nothing
        returning * into m;
      if found then
        return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
      end if;
      -- Another key's marker under this one's ledger_key (two keys of one SHA-256) isn't read, so the insert below
      -- refuses it.
      select * into m from public.levee_once o
        where o.ledger_key = v_ledger_key and o.scope is not distinct from v_scope and o.holder = v_holder
          and o.every_holder = public.levee_holders_any() and o.effect = p_effect and o.key = p_key for update;
      exit when found;
      -- Neither inserted nor read: gone since (swept), so claimed again, or another key's, refused.
      insert into public.levee_once as o (id, scope, holder, every_holder, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
        values (gen_random_uuid(), v_scope, v_holder, public.levee_holders_any(), p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
        on conflict on constraint levee_once_effect do update set ledger_key = excluded.ledger_key
          where public.levee_ledger_taken((o.scope, o.holder, o.every_holder, o.effect, o.key) is distinct from (excluded.scope, excluded.holder, excluded.every_holder, excluded.effect, excluded.key),
            format('Once marker %s of %s is held under another key with the same ledger key', p_key, p_effect))
        returning * into m;
      if found then
        return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
      end if;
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
        and scope is not distinct from public.levee_billed_send_scope() and holder = public.levee_holder() and every_holder = public.levee_holders_any();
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
        and scope is not distinct from public.levee_billed_send_scope() and holder = public.levee_holder() and every_holder = public.levee_holders_any();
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
      where id = p_id and state = 'pending' and scope is not distinct from public.levee_billed_send_scope() and holder = public.levee_holder() and every_holder = public.levee_holders_any()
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
-- A consent the app decides on (0.21.0): its turn taken to be staged, then its tokens kept beside the ones sent, until the
-- app confirms them in its own write, rejects them, a newer turn or a disconnect supersedes them, or staged_until passes.
alter table public.levee_oauth_grant add column if not exists pending_staged boolean not null default false;
alter table public.levee_oauth_grant add column if not exists staged bigint;
alter table public.levee_oauth_grant add column if not exists staged_access bytea;
alter table public.levee_oauth_grant add column if not exists staged_access_until timestamptz;
alter table public.levee_oauth_grant add column if not exists staged_refresh bytea;
alter table public.levee_oauth_grant add column if not exists staged_until timestamptz;
-- A consent the app confirmed as continuing the one it replaced (0.22.0): the generation its line began at, valid only
-- while line_of is the generation that stands. Every other change of generation leaves line_of behind (generations only
-- grow), so a consent no one continued is a line of its own without any writer but the continuing confirm touching these.
alter table public.levee_oauth_grant add column if not exists line bigint;
alter table public.levee_oauth_grant add column if not exists line_of bigint;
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
create table if not exists public.levee_oauth_attempt (
  provider text not null,
  connection text not null,
  schema_name text not null,
  table_name text not null,
  row_key uuid not null,
  grant_id uuid not null,
  row_holder text,
  consent bigint not null,
  id uuid not null,
  scope text not null,
  digest bytea not null check (octet_length(digest) = 32),
  subject text not null,
  holder text not null,
  client_id text not null,
  redirect_uri text not null,
  verifier bytea not null,
  until timestamptz not null,
  primary key (provider, connection)
);
create unique index if not exists levee_oauth_attempt_digest on public.levee_oauth_attempt (provider, digest);
-- A person's consent for a holder they don't hold (0.21.0): begun consenting, under one sign-in and one access word, and
-- finished only so. An ordinary attempt keeps none of them, as before.
alter table public.levee_oauth_attempt add column if not exists consenting boolean not null default false;
alter table public.levee_oauth_attempt add column if not exists session text;
alter table public.levee_oauth_attempt add column if not exists access text;
revoke all on table public.levee_oauth_attempt from public;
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
drop function if exists public.levee_oauth_consent_turn(text, boolean, text, text, bytea);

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
-- How the row's table is isolated, proven from its policy as Levee's installers write it (TableIsolation's proof):
-- forced row-level security, one policy alone (and Levee's restrictive holder policy), levee_scope, for every command, permissive, to public, depending on
-- levee_platform(), levee_scope() and one column of its own table and nothing else, its predicate exactly one that
-- EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation prints for that column, or that one with
-- each call read once a statement. Never as a caller says:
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
        -- Beside it, Levee's holder policy alone (0.17.0), whole, as TableIsolation proves it: restrictive, for every command,
        -- its check its using, over one column of a key's type, reading Levee's two holder functions alone, its predicate
        -- exactly the one EnableScopeHolderIsolation writes, or that one with each call read once a statement.
        and not exists (select 1 from pg_catalog.pg_policy o where o.polrelid = p.polrelid and o.oid <> p.oid
          -- Unknown is no proof: a holder policy with no check is refused, not passed over.
          and (o.polname = 'levee_holder' and not o.polpermissive and o.polcmd = '*' and o.polroles = '{0}'::oid[]
            and pg_catalog.pg_get_expr(o.polwithcheck, o.polrelid) = pg_catalog.pg_get_expr(o.polqual, o.polrelid)
            and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid
              and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = o.polrelid)))
            and array(select distinct d.refobjid from pg_catalog.pg_depend d
                  where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
              = array(select f from unnest(array[to_regprocedure('public.levee_holder()')::oid,
                  to_regprocedure('public.levee_holders_any()')::oid]) f order by 1)
            and exists (select 1 from pg_catalog.pg_attribute a
              cross join lateral (select pg_catalog.quote_ident(a.attname) as name,
                case when a.atttypid = 'pg_catalog.text'::regtype then pg_catalog.quote_ident(a.attname) else '(' || pg_catalog.quote_ident(a.attname) || ')::text' end as owner) h
              where a.attrelid = o.polrelid and a.atttypid in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype)
                and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d
                  where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid and d.refclassid = 'pg_catalog.pg_class'::regclass
                    and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
                and pg_catalog.pg_get_expr(o.polqual, o.polrelid) in (
                  '(levee_holders_any() OR (' || h.name || ' IS NULL) OR (' || h.owner || $s$ = (NULLIF(levee_holder(), ''::text) COLLATE "C")))$s$,
                  '(( SELECT levee_holders_any() AS levee_holders_any) OR (' || h.name || ' IS NULL) OR (' || h.owner
                    || $s$ = (( SELECT NULLIF(levee_holder(), ''::text) AS "nullif") COLLATE "C")))$s$))) is not true)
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
      -- The key compared with the owner's own text, byte for byte, as LeveeSchema.Keyed writes it: each call as it is,
      -- or each read once a statement, as TableIsolation reads either.
      v_owner := case when v_type = 'text' then v_column else '(' || v_column || ')::text' end;
      foreach v_scope in array array['levee_scope()', $s$split_part(levee_scope(), ':'::text, 1)$s$] loop
        if v_using in ('(levee_platform() OR (' || v_owner || $s$ = (NULLIF($s$ || v_scope || $s$, ''::text) COLLATE "C")))$s$,
            '(( SELECT levee_platform() AS levee_platform) OR (' || v_owner || $s$ = (( SELECT NULLIF($s$ || v_scope || $s$, ''::text) AS "nullif") COLLATE "C")))$s$) then
          return v_scope like E'%split\\_part(%';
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
        pending_staged = false, staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
        updated_at = clock_timestamp()
      where r.connection = v_connection;
    -- Only tidied: an attempt begun before this retirement can't finish (its grant's consent moved on), so none is waited for.
    delete from public.levee_oauth_attempt a where a.ctid in
      (select x.ctid from public.levee_oauth_attempt x where x.connection = v_connection for update skip locked);
    return null;
  end $$;
-- The code recorded and a consent's turn taken, in one commit, with the home its tokens are sealed under: no turn when
-- the code was recorded before, in any scope.
-- The code recorded and a turn taken on the grant already held, for a consent begun by the app or by its attempt.
create or replace function public.levee_oauth_consent_turn(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_digest bytea,
  p_staged boolean)
  returns table (turn bigint, home text) language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_turn bigint;
  declare g public.levee_oauth_grant;
  begin
    -- The grant held before the code is recorded: every writer takes the grant, then an attempt, then a code.
    g := public.levee_oauth_grant_held(p_home, p_partitioned, p_provider, p_connection, true);
    insert into public.levee_oauth_code (provider, digest, scope, connection, at)
      values (p_provider, p_digest, p_home, p_connection, clock_timestamp())
      on conflict do nothing;
    if not found then
      return query select null::bigint, p_home;
      return;
    end if;
    -- Retired: the code stays spent, and no turn is taken; no home tells it from a code delivered before.
    if public.levee_oauth_grant_gone(p_connection) then
      return query select null::bigint, null::text;
      return;
    end if;
    -- A newer turn supersedes a consent still waiting for the app's decision; whether this one waits is kept with it.
    update public.levee_oauth_grant r set consent = r.consent + 1, pending = r.consent + 1, pending_staged = p_staged,
        staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = p_connection
      returning r.pending into v_turn;
    return query select v_turn, p_home;
  end $$;
create or replace function public.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_digest bytea)
  returns table (turn bigint, home text) language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    return query select t.turn, t.home
      from public.levee_oauth_consent_turn(v_home, v_partitioned, p_provider, format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant), p_digest, false) t;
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
    -- A turn taken to wait for the app's decision is kept only as one: never sent before the app confirms it.
    if g.pending_staged then
      return false;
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
    -- A consent held as none (0) is no consent, answered as one never made while none stands.
    if p_generation is not null and coalesce(g.generation, 0) <> p_generation then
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
    -- Only tidied: an attempt begun before this disconnect can't finish (the consent below moves on), so none is waited for.
    delete from public.levee_oauth_attempt a where a.ctid in
      (select x.ctid from public.levee_oauth_attempt x where x.provider = p_provider and x.connection = v_connection for update skip locked);
    -- Retired stays retired: a disconnect never makes a grant its row no longer names consentable again.
    if public.levee_oauth_grant_gone(v_connection) then
      return;
    end if;
    update public.levee_oauth_grant r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
        access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
        pending_staged = false, staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
        updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
  end $$;
-- A consent's tokens kept as turn p_turn's pending generation, beside the ones sent, while that turn is the one pending
-- and was taken to be staged; acknowledged, and not written again, once it was. Forgotten p_lifetime after, by the store's clock.
create or replace function public.levee_oauth_consent_stage(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint, p_access bytea, p_left interval, p_refresh bytea, p_lifetime interval)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    if p_lifetime is null or p_lifetime <= interval '0' then
      raise exception 'A staged consent is kept for a lifetime' using errcode = '22023';
    end if;
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    if g.connection is null or public.levee_oauth_grant_gone(v_connection) then
      return false;
    end if;
    if g.pending is distinct from p_turn then
      return g.staged is not distinct from p_turn;
    end if;
    if not g.pending_staged then
      return false;
    end if;
    update public.levee_oauth_grant r set pending = null, pending_staged = false, staged = p_turn, staged_access = p_access,
        staged_access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
        staged_refresh = p_refresh, staged_until = clock_timestamp() + p_lifetime, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
    return true;
  end $$;
-- Turn p_turn's pending generation made the one that stands, in the caller's transaction, with the row held: its tokens the
-- ones sent from now, every refresh claimed under the one before let go, and a send of it fenced by the generation.
-- 'superseded' where it's no longer pending, or its lifetime passed by the store's clock once the row is held. Where the
-- app declares it continues consent p_continues (0.22.0), that must be the one that stands, a consent (none disconnected,
-- retired or never made): it is the one that stood as this turn was taken, since a newer turn, a disconnect or a
-- retirement clears what's staged, and an older turn's end is refused while this one is pending. Otherwise
-- 'discontinued', nothing written; continued, the new generation keeps the replaced one's line.
create or replace function public.levee_oauth_consent_confirm(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint, p_continues bigint)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    if g.connection is null or public.levee_oauth_grant_gone(v_connection) or g.staged is distinct from p_turn or g.staged_until <= clock_timestamp() then
      return 'superseded';
    end if;
    if p_continues is not null and (g.generation is distinct from p_continues or g.generation = 0 or g.state = 'none') then
      return 'discontinued';
    end if;
    update public.levee_oauth_grant r set generation = p_turn, issuance = r.issuance + 1, state = 'connected',
        access_token = r.staged_access, access_until = r.staged_access_until, refresh_token = r.staged_refresh,
        claim = null, claimed_until = null, ended_claim = null,
        staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
        line = case when p_continues is null then r.line when r.line_of = r.generation then r.line else r.generation end,
        line_of = case when p_continues is null then r.line_of else p_turn end,
        updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
    return 'confirmed';
  end $$;
-- 0.21's confirm, for a Host of it still running through the upgrade: a confirm continuing nothing.
create or replace function public.levee_oauth_consent_confirm(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint)
  returns boolean language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_oauth_consent_confirm(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_turn, null) = 'confirmed' $$;
-- Turn p_turn's pending generation forgotten, where it's still the one pending; nothing else.
create or replace function public.levee_oauth_consent_reject(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    update public.levee_oauth_grant r set staged = null, staged_access = null, staged_access_until = null, staged_refresh = null,
        staged_until = null, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection and r.staged = p_turn;
  end $$;
-- The generation that stands, as the caller's transaction reads it: 0 where the grant was never consented to. Nothing held.
create or replace function public.levee_oauth_grant_generation(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid)
  returns bigint language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_generation bigint;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    select r.generation into v_generation from public.levee_oauth_grant r
      where r.provider = p_provider and r.connection = format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
    if found and not exists (select 1 from public.levee_oauth_grant r
        where r.provider = p_provider and r.connection = format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant)
          and r.scope = v_home and r.partitioned = v_partitioned) then
      raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', v_home
        using errcode = 'LV005';
    end if;
    return coalesce(v_generation, 0);
  end $$;
-- Turn p_turn's pending access token, for its reads of who consented, while it's pending and live by the store's clock
-- once the row is held; nothing where it isn't. Nothing written.
create or replace function public.levee_oauth_staged_read(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint)
  returns table (home text, access_token bytea) language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare v_now timestamptz;
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    v_now := clock_timestamp();
    if g.connection is null or public.levee_oauth_grant_gone(v_connection) or g.staged is distinct from p_turn or g.staged_until <= v_now
        or g.staged_access is null or g.staged_access_until <= v_now then
      return;
    end if;
    return query select v_home, g.staged_access;
  end $$;
-- Whether turn p_turn is still pending as its read is handed to the wire, the row held until the caller's transaction ends.
create or replace function public.levee_oauth_staged_hand(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_turn bigint)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    return g.connection is not null and not public.levee_oauth_grant_gone(v_connection) and g.staged is not distinct from p_turn
      and g.staged_until > clock_timestamp();
  end $$;
-- Consents no one decided on past their lifetime, and attempts past theirs, forgotten: a platform transaction's alone, as
-- Levee's own sweeps run it.
create or replace function public.levee_oauth_sweep() returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'Consents and attempts past their lifetime are swept across every scope, by a platform transaction' using errcode = '42501';
    end if;
    update public.levee_oauth_grant r set staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null
      where r.staged is not null and r.staged_until <= clock_timestamp();
    delete from public.levee_oauth_attempt a where a.until <= clock_timestamp();
  end $$;
-- A consent begun, in the operation's own transaction, the grant never held: kept as the one attempt waiting for the
-- grant's callback, in place of any begun before; false where the row's grant was retired. A person's consent for a holder
-- (p_consenting) keeps the sign-in and the access word it was begun under.
create or replace function public.levee_oauth_attempt_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_row_holder text, p_id uuid, p_digest bytea, p_subject text, p_client_id text, p_redirect_uri text, p_verifier bytea, p_until timestamptz,
  p_consenting boolean, p_session text, p_access text)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  begin
    if p_consenting is null or (p_consenting and (p_session is null or p_access is null)) or (not p_consenting and (p_session is not null or p_access is not null)) then
      raise exception 'A consent''s attempt for a holder keeps its sign-in and access word, and an ordinary one neither' using errcode = '22023';
    end if;
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    -- Read, never held: a begin's transaction is the operation's, and a send later in it takes the grant beside.
    if exists (select 1 from public.levee_oauth_grant r where r.provider = p_provider and r.connection = v_connection
               and (r.scope is distinct from v_home or r.partitioned is distinct from v_partitioned)) then
      raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', v_home
        using errcode = 'LV005';
    end if;
    if public.levee_oauth_grant_gone(v_connection) then
      return false;
    end if;
    -- The grant's consent as it stands now: a disconnect, or another consent, committed after this read ends the attempt.
    insert into public.levee_oauth_attempt (provider, connection, schema_name, table_name, row_key, grant_id, row_holder, consent, id, scope, digest,
        subject, holder, client_id, redirect_uri, verifier, until, consenting, session, access)
      values (p_provider, v_connection, p_schema, p_table, p_key, p_grant, p_row_holder,
        coalesce((select r.consent from public.levee_oauth_grant r where r.provider = p_provider and r.connection = v_connection), 0),
        p_id, p_scope, p_digest, p_subject,
        coalesce(current_setting('levee.holder', true), ''), p_client_id, p_redirect_uri, p_verifier, p_until, p_consenting, p_session, p_access)
      on conflict (provider, connection) do update set row_holder = excluded.row_holder, consent = excluded.consent, id = excluded.id, scope = excluded.scope, digest = excluded.digest, subject = excluded.subject,
        holder = excluded.holder, client_id = excluded.client_id, redirect_uri = excluded.redirect_uri, verifier = excluded.verifier, until = excluded.until,
        consenting = excluded.consenting, session = excluded.session, access = excluded.access;
    return true;
  end $$;
-- 0.20's begin, for a Host of it still running through the upgrade: an ordinary attempt.
create or replace function public.levee_oauth_attempt_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_row_holder text, p_id uuid, p_digest bytea, p_subject text, p_client_id text, p_redirect_uri text, p_verifier bytea, p_until timestamptz)
  returns boolean language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_oauth_attempt_begin(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_row_holder, p_id, p_digest, p_subject,
    p_client_id, p_redirect_uri, p_verifier, p_until, false, null, null) $$;
-- The attempt a callback's state names, as its caller may finish it: begun in the transaction's own scope, by
-- p_subject, holding the transaction's holder, consenting or not as it's asked, under the sign-in and access word it was
-- begun under, and not ended. Nothing consumed; no row where none is.
create or replace function public.levee_oauth_attempt_read(p_scope text, p_provider text, p_digest bytea, p_subject text, p_consenting boolean,
  p_session text, p_access text)
  returns table (database text, schema_name text, table_name text, row_key uuid, grant_id uuid, row_holder text, id uuid, client_id text,
    redirect_uri text, verifier bytea, until timestamptz)
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_oauth_grant_scope(p_scope);
  begin
    return query select current_database()::text, a.schema_name, a.table_name, a.row_key, a.grant_id, a.row_holder, a.id, a.client_id,
        a.redirect_uri, a.verifier, a.until
      from public.levee_oauth_attempt a
      where a.provider = p_provider and a.digest = p_digest and a.scope = v_scope and a.subject = p_subject
        and a.holder = coalesce(current_setting('levee.holder', true), '') and a.until > clock_timestamp()
        and a.consenting = coalesce(p_consenting, false) and a.session is not distinct from p_session and a.access is not distinct from p_access;
  end $$;
-- 0.20's read, for a Host of it still running through the upgrade: an ordinary attempt alone.
create or replace function public.levee_oauth_attempt_read(p_scope text, p_provider text, p_digest bytea, p_subject text)
  returns table (database text, schema_name text, table_name text, row_key uuid, grant_id uuid, row_holder text, id uuid, client_id text,
    redirect_uri text, verifier bytea, until timestamptz)
  language sql stable security definer set search_path = public, pg_temp
  as $$ select * from public.levee_oauth_attempt_read(p_scope, p_provider, p_digest, p_subject, false, null, null) $$;
-- A callback's attempt finished, with the grant held: still the one waiting (p_id), the caller's, as it was begun, not
-- ended, so taken; then its code recorded and a turn taken, in the one commit, so a disconnect is before it (no attempt) or
-- fences its turn, the turn kept to wait for the app's decision where p_staged. No turn and a home: the attempt wasn't
-- there to take, or its code was delivered before; no home: retired. Busy: another transaction holds it, so nothing was
-- taken and the same callback may come again.
do $levee$
begin
  if to_regprocedure('public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea)') is not null
      and pg_catalog.pg_get_function_result(to_regprocedure('public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea)')) not like '%busy%' then
    drop function public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea);
  end if;
end $levee$;
create or replace function public.levee_oauth_attempt_finish(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_id uuid, p_until timestamptz, p_subject text, p_digest bytea, p_consenting boolean, p_session text, p_access text, p_staged boolean)
  returns table (turn bigint, home text, taken boolean, busy boolean) language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    -- A holder's consent is always the app's to decide on: never sent before it's confirmed.
    if p_staged is null or (coalesce(p_consenting, false) and not p_staged) then
      raise exception 'A consent for a holder is finished pending the app''s decision' using errcode = '22023';
    end if;
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
    -- Never waited for under the grant: one a begin is replacing, its transaction open, is busy, not ended, since it stands
    -- again where that begin rolls back.
    begin
      delete from public.levee_oauth_attempt a where a.ctid in
        (select x.ctid from public.levee_oauth_attempt x
         where x.provider = p_provider and x.connection = v_connection and x.id = p_id and x.until = p_until and x.scope = p_scope
           and x.subject = p_subject and x.holder = coalesce(current_setting('levee.holder', true), '') and x.until > clock_timestamp()
           and x.consent = g.consent
           and x.consenting = coalesce(p_consenting, false) and x.session is not distinct from p_session and x.access is not distinct from p_access
         for update nowait);
    exception when lock_not_available then
      return query select null::bigint, v_home, false, true;
      return;
    end;
    if not found then
      return query select null::bigint, v_home, false, false;
      return;
    end if;
    return query select t.turn, t.home, true, false from public.levee_oauth_consent_turn(v_home, v_partitioned, p_provider, v_connection, p_digest, p_staged) t;
  end $$;
-- 0.20's finish, for a Host of it still running through the upgrade: an ordinary attempt, its consent kept as it's exchanged.
create or replace function public.levee_oauth_attempt_finish(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
  p_id uuid, p_until timestamptz, p_subject text, p_digest bytea)
  returns table (turn bigint, home text, taken boolean, busy boolean) language sql security definer set search_path = public, pg_temp
  as $$ select * from public.levee_oauth_attempt_finish(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_id, p_until, p_subject, p_digest,
    false, null, null, false) $$;
revoke all on function public.levee_oauth_consent_turn(text, boolean, text, text, bytea, boolean) from public;
revoke all on function public.levee_oauth_grant_scope(text) from public;
revoke all on function public.levee_oauth_grant_kind(text, text) from public;
revoke all on function public.levee_oauth_grant_home(text, text, text) from public;
revoke all on function public.levee_oauth_grant_held(text, boolean, text, text, boolean) from public;
revoke all on function public.levee_oauth_grant_gone(text) from public;
revoke all on function public.levee_oauth_grant_retire() from public;
revoke all on function public.levee_oauth_sweep() from public;
revoke all on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval) from public;
revoke all on function public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea) from public;
revoke all on function public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea) from public;
revoke all on function public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) from public;
revoke all on function public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz) from public;
revoke all on function public.levee_oauth_attempt_read(text, text, bytea, text) from public;
revoke all on function public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea) from public;
revoke all on function public.levee_oauth_consent_stage(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea, interval) from public;
revoke all on function public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint) from public;
revoke all on function public.levee_oauth_consent_reject(text, text, text, text, uuid, uuid, bigint) from public;
revoke all on function public.levee_oauth_grant_generation(text, text, text, text, uuid, uuid) from public;
revoke all on function public.levee_oauth_staged_read(text, text, text, text, uuid, uuid, bigint) from public;
revoke all on function public.levee_oauth_staged_hand(text, text, text, text, uuid, uuid, bigint) from public;
revoke all on function public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz, boolean, text, text) from public;
revoke all on function public.levee_oauth_attempt_read(text, text, bytea, text, boolean, text, text) from public;
revoke all on function public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea, boolean, text, text, boolean) from public;
revoke all on function public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval), public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea), public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea), public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) to %I', public.levee_runtime());
    execute format('grant execute on function public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz), public.levee_oauth_attempt_read(text, text, bytea, text), public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea) to %I', public.levee_runtime());
    execute format('grant execute on function public.levee_oauth_consent_stage(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea, interval), public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_consent_reject(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_grant_generation(text, text, text, text, uuid, uuid), public.levee_oauth_staged_read(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_staged_hand(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz, boolean, text, text), public.levee_oauth_attempt_read(text, text, bytea, text, boolean, text, text), public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea, boolean, text, text, boolean) to %I', public.levee_runtime());
    execute format('grant execute on function public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint) to %I', public.levee_runtime());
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
-- The holder its job was authorized holding, and its caller's (0.17.0), so a discard settled later holds them: null for none.
alter table public.levee_job_end add column if not exists holder text;
alter table public.levee_job_end add column if not exists caller_holder text;
alter table public.levee_job_end add column if not exists every_holder boolean not null default false;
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
           and e.scope = public.levee_scope() and e.platform = public.levee_platform()
           and coalesce(e.holder, '') = public.levee_holder() $$;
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
    -- Under the job's end lock, held until the end commits: staff's retry, which takes it to run the job again, either
    -- waits for this end and finds it decided, or goes first and leaves this one a job no longer ended. Never the
    -- job's row, which Oxbow's completer may hold as it waits on the hook deciding this.
    perform pg_advisory_xact_lock(1818588776, hashtext(p_jobs::oid::text || '/' || p_job));
    -- And of the execution Oxbow ended, where the hook names it: one staff ran again since is no longer ended by it.
    execute format('select state::text in (''cancelled'', ''discarded'') and public.levee_oxbow_runs_as(kind, '
      || 'public.levee_oxbow_caller(kind, args, metadata), false) and (nullif(current_setting(''levee.job_end_ended'', true), '''') is null '
      || 'or attempted_at is not distinct from nullif(current_setting(''levee.job_end_ended'', true), '''')::timestamptz) from %s where id = $1', p_jobs)
      into v_final using p_job;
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
      error_kind, attempts, may_have_reached, discard, discard_input, sealed, member, access, guest, bound, holder, caller_holder, every_holder)
      values (p_jobs, p_job, 'pending_discard', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', p_caller_scope, p_credential, p_ended, p_code, p_kind, p_attempts, v_reached,
        p_discard, p_input, p_sealed, coalesce(current_setting('levee.membered', true), '') = 'on',
        nullif(coalesce(current_setting('levee.access', true), ''), '')::jsonb, coalesce(current_setting('levee.guest', true), '') = 'on',
        nullif(coalesce(current_setting('levee.job_bound', true), ''), '')::jsonb, nullif(public.levee_holder(), ''),
        nullif(coalesce(current_setting('levee.caller_holder', true), ''), ''), public.levee_holders_any())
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
    v_state text;
    v_attempted timestamptz;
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
    elsif exists (select 1 from public.levee_process_job_table t where t.job_table = p_jobs) then
      -- An end Oxbow decided, under the job's end lock as levee_job_end_held takes it: staff's retry either waits for
      -- this end, or has run the job again, which its run decides.
      perform pg_advisory_xact_lock(1818588776, hashtext(p_jobs::oid::text || '/' || p_job));
      execute format('select state::text, attempted_at from %s where id = $1', p_jobs) into v_state, v_attempted using p_job;
      -- An execution staff ran again since the hook was told of it: its end is the new run's to decide.
      if v_state is not null and nullif(current_setting('levee.job_end_ended', true), '') is not null
         and v_attempted is distinct from nullif(current_setting('levee.job_end_ended', true), '')::timestamptz then
        return;
      end if;
    end if;
    update public.levee_job_end e set state = 'discard_refused', refused = p_refused, settled_at = clock_timestamp()
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard';
    if not found then
      if v_state is not null and v_state not in ('cancelled', 'discarded') then
        return;
      end if;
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
-- whose audit names no scope, a backfill's, raw SQL's), any holder's. Read as the platform for the probe alone: the settings are
-- put back on the way out, and an error rolls them back with the statement. Answers yes or no, nothing of what it found.
create index if not exists levee_audit_partition on public.levee_audit (split_part(scope, ':', 1));
create or replace function public.levee_partition_written(p_partition text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_membered text := coalesce(current_setting('levee.membered', true), '');
  declare v_platform text := coalesce(current_setting('levee.platform', true), '');
  declare v_holders text := coalesce(current_setting('levee.holders', true), '');
  declare v_after text := replace(replace(replace(p_partition, E'\\', E'\\\\'), '%', E'\\%'), '_', E'\\_') || ':%';
  declare v_written boolean;
  declare v_table record;
  begin
    perform set_config('levee.membered', 'off', true);
    perform set_config('levee.platform', 'on', true);
    perform set_config('levee.holders', 'any', true);
    v_written := exists (select 1 from public.levee_audit a
        where split_part(a.scope, ':', 1) = p_partition)
      or exists (select 1 from public.levee_billed_send b where b.scope = p_partition or b.scope like v_after)
      or exists (select 1 from public.levee_once o where o.scope = p_partition or o.scope like v_after)
      or (to_regclass('public.levee_usage') is not null
        and exists (select 1 from public.levee_usage u where u.scope = p_partition or u.scope like v_after));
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
      where p.polname in ('levee_scope', 'levee_partition_read')
        -- The audit's are read above by its own scope alone: their policies read a parent beside it.
        and p.polrelid not in ('public.levee_audit'::regclass, 'public.levee_audit_aggregate'::regclass, 'public.levee_audit_part'::regclass)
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
    perform set_config('levee.holders', v_holders, true);
    perform set_config('levee.membered', v_membered, true);
    return v_written;
  end $$;
revoke all on function public.levee_partition_written(text) from public;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_membership_found(text)')) = 'TABLE(o_role text, o_joined boolean)' then
    execute 'drop function public.levee_membership_found(text)';
  end if;
end $levee$;
-- The caller the transaction's partition's first member, holding p_top: after the partition's turn, refused where it
-- has a member or anything was ever written in it. Answers the caller's own roles when they became a member while it waited.
create or replace function public.levee_membership_found(p_top text) returns table (o_roles text[], o_joined boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_joining('found');
  declare v_subject text := current_setting('levee.subject', true);
  declare v_roles text[];
  begin
    if coalesce(p_top, '') = '' then
      raise exception 'A partition is founded as its top role' using errcode = '22023';
    end if;
    -- The mapping's lock before the turn, as a move takes it before the mapping's rows: a partition under a parent
    -- is that parent's, so it's taken.
    perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || v_partition, 0));
    perform public.levee_membership_turn(v_partition);
    select m.declared_roles into v_roles from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    if v_roles is null then
      if exists (select 1 from public.levee_membership m where m.partition = v_partition)
        or exists (select 1 from public.levee_read_generation g where g.partition = v_partition)
        or exists (select 1 from public.levee_scope_parent p where p.partition = v_partition)
        or public.levee_partition_written(v_partition) then
        raise exception 'The partition % is taken', v_partition using errcode = 'LV002';
      end if;
      insert into public.levee_membership (partition, subject, declared_roles) values (v_partition, v_subject, array[p_top]);
    end if;
    perform set_config('levee.member', '=' || v_partition, true);
    return query select coalesce(v_roles, array[p_top]), v_roles is null;
  end $$;
revoke all on function public.levee_membership_joining(text) from public;
revoke all on function public.levee_membership_found(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_found(text) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_parent_membership (
  parent text not null check (parent <> ''),
  subject text not null check (subject <> ''),
  declared_roles text[] not null,
  tenant_roles uuid[] not null default '{}',
  granted_at timestamptz not null default now(),
  primary key (parent, subject),
  constraint levee_parent_membership_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null)
);
alter table public.levee_parent_membership add column if not exists tenant_roles uuid[] not null default '{}';
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('public.levee_parent_membership') and a.attname = 'role' and not a.attisdropped) then
    alter table public.levee_parent_membership add column declared_roles text[];
    update public.levee_parent_membership set declared_roles = array[role];
    alter table public.levee_parent_membership alter column declared_roles set not null;
    alter table public.levee_parent_membership drop column role;
    alter table public.levee_parent_membership add constraint levee_parent_membership_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null);
  end if;
end $levee$;
create index if not exists levee_parent_membership_subject on public.levee_parent_membership (subject);
revoke all on table public.levee_parent_membership from public;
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
  as $$ select exists (select 1 from public.levee_membership m where m.partition = p_partition and p_top = any (m.declared_roles))
    or exists (select 1 from public.levee_scope_parent p join public.levee_parent_membership g on g.parent = p.parent
               where p.partition = p_partition and p_top = any (g.declared_roles)) $$;
-- 0.25.0's shapes, a set of roles where one was: each dropped while it's still the one before, so the next makes it anew.
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_membership_pin_inherited()')) = 'TABLE(o_role text, o_parent_role text)' then
    execute 'drop function public.levee_membership_pin_inherited()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_membership_pin(text)')) = 'text' then
    execute 'drop function public.levee_parent_membership_pin(text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_members_of(text)')) = 'TABLE(subject text, role text)' then
    execute 'drop function public.levee_parent_members_of(text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_membership_list()')) = 'TABLE(subject text, role text)' then
    execute 'drop function public.levee_parent_membership_list()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_membership_mine()')) = 'TABLE(parent text, role text)' then
    execute 'drop function public.levee_parent_membership_mine()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_membership_admin_list(text)')) = 'TABLE(subject text, role text)' then
    execute 'drop function public.levee_parent_membership_admin_list(text)';
  end if;
end $levee$;
drop function if exists public.levee_parent_membership_set(text, text, text, text);
drop function if exists public.levee_parent_membership_grant(text, text, text);
drop function if exists public.levee_parent_membership_admin_grant(text, text, text, text);
-- A member's roles in the transaction's partition, their own and those their parent's membership gives, kept apart,
-- pinning the transaction to the partition where either is found, and its parent (none included), in one look at the
-- mapping: a write holds its own row, the mapping's and the parent's membership row for share, so a revoke, a change of
-- roles or a move waits for its commit. Of their tenant roles, those granting here (their own homed at the partition or
-- its parent, their parent's homed at the parent), and the words those grant, each role's row held for share in a write
-- too, so an edit or a removal waits for it. levee.member_inherited says the roles are the parent's alone.
create or replace function public.levee_membership_pin_inherited()
  returns table (o_roles text[], o_parent_roles text[], o_tenant_roles uuid[], o_parent_tenant_roles uuid[], o_tenant_access text[])
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_write boolean := current_setting('transaction_read_only') <> 'on';
  declare v_roles text[];
  declare v_tenant uuid[];
  declare v_parent text;
  declare v_parent_roles text[];
  declare v_parent_tenant uuid[];
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform() or v_partition = '' or v_subject = '' then
      return query select null::text[], null::text[], '{}'::uuid[], '{}'::uuid[], '{}'::text[];
      return;
    end if;
    if v_write then
      select m.declared_roles, m.tenant_roles into v_roles, v_tenant from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    else
      select m.declared_roles, m.tenant_roles into v_roles, v_tenant from public.levee_membership m where m.partition = v_partition and m.subject = v_subject;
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
        select g.declared_roles, g.tenant_roles into v_parent_roles, v_parent_tenant from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
      else
        select g.declared_roles, g.tenant_roles into v_parent_roles, v_parent_tenant from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
      end if;
    end if;
    v_tenant := coalesce(v_tenant, '{}');
    v_parent_tenant := coalesce(v_parent_tenant, '{}');
    if cardinality(v_tenant) + cardinality(v_parent_tenant) > 0 then
      if v_write then
        perform 1 from public.levee_tenant_role r
          where (r.id = any (v_tenant) and (r.partition = v_partition or r.parent = v_parent)) or (r.id = any (v_parent_tenant) and r.parent = v_parent)
          order by r.id for share;
      end if;
      v_tenant := array(select r.id from public.levee_tenant_role r
        where r.id = any (v_tenant) and (r.partition = v_partition or r.parent = v_parent) order by r.id);
      v_parent_tenant := array(select r.id from public.levee_tenant_role r where r.id = any (v_parent_tenant) and r.parent = v_parent order by r.id);
    end if;
    perform set_config('levee.parent', '=' || coalesce(v_parent, ''), true);
    if v_roles is not null or v_parent_roles is not null then
      perform set_config('levee.member', '=' || v_partition, true);
      perform set_config('levee.member_inherited', case when v_roles is null then 'on' else '' end, true);
    end if;
    return query select v_roles, v_parent_roles, v_tenant, v_parent_tenant, case when cardinality(v_tenant) + cardinality(v_parent_tenant) = 0 then '{}'::text[]
      else array(select distinct a from public.levee_tenant_role r cross join lateral unnest(r.access) a where r.id = any (v_tenant || v_parent_tenant) order by a) end;
  end $$;
-- A member's roles at p_parent's level, pinning the transaction to that parent: a write after the parent's turn, its row
-- held for share; null, pinning nothing, where they hold none or the transaction isn't a member's at no partition. Of
-- their tenant roles, the parent's, and the words those grant, each role's row held for share in a write.
create or replace function public.levee_parent_membership_pin(p_parent text)
  returns table (o_roles text[], o_tenant_roles uuid[], o_tenant_access text[])
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_parent text;
  declare v_roles text[];
  declare v_tenant uuid[];
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform()
      or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      return query select null::text[], '{}'::uuid[], '{}'::text[];
      return;
    end if;
    v_parent := public.levee_parent_key(p_parent);
    if current_setting('transaction_read_only') = 'on' then
      select g.declared_roles, g.tenant_roles into v_roles, v_tenant from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
    else
      perform public.levee_parent_membership_turn(v_parent);
      select g.declared_roles, g.tenant_roles into v_roles, v_tenant from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
      perform 1 from public.levee_tenant_role r where r.id = any (coalesce(v_tenant, '{}')) and r.parent = v_parent order by r.id for share;
    end if;
    v_tenant := array(select r.id from public.levee_tenant_role r where r.id = any (coalesce(v_tenant, '{}')) and r.parent = v_parent order by r.id);
    if v_roles is not null then
      perform set_config('levee.parent', '=' || v_parent, true);
      perform set_config('levee.parent_member', '=' || v_parent, true);
    end if;
    return query select v_roles, v_tenant,
      array(select distinct a from public.levee_tenant_role r cross join lateral unnest(r.access) a where r.id = any (v_tenant) order by a);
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
-- A parent's members and its memberships changed, by the parent's spelled key:
-- what a member's call at its level and the platform's naming the parent both do, so they hold one rule. Neither
-- checks who calls nor takes the parent's turn, so they're granted to no one.
create or replace function public.levee_parent_members_of(p_parent text) returns table (subject text, declared_roles text[], tenant_roles uuid[]) language sql stable
  set search_path = public, pg_temp
  as $$ select g.subject, g.declared_roles, public.levee_tenant_roles_at(p_parent, g.tenant_roles)
        from public.levee_parent_membership g where g.parent = p_parent order by g.subject $$;
-- p_subject a member of p_parent holding p_roles and p_tenant (each a role p_parent defined, held from change until this
-- commits), the whole set in place of any they held, leaving it a holder of p_top.
create or replace function public.levee_parent_membership_set(p_parent text, p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_roles text[] := public.levee_roles(p_roles, p_tenant);
  declare v_tenant uuid[] := public.levee_tenant_ids(p_tenant);
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and its roles' using errcode = '22023';
    end if;
    if not public.levee_tenant_roles_hold(null, p_parent, v_tenant) then
      raise exception 'A role granted at % isn''t one it defined', p_parent using errcode = 'LV011';
    end if;
    insert into public.levee_parent_membership as g (parent, subject, declared_roles, tenant_roles) values (p_parent, p_subject, v_roles, v_tenant)
      on conflict (parent, subject) do update set declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles,
        granted_at = case when g.declared_roles = excluded.declared_roles and g.tenant_roles = excluded.tenant_roles then g.granted_at else now() end;
    if not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and p_top = any (g.declared_roles)) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;
-- p_subject no longer a member of p_parent: false when it wasn't one; refused where it was the last holder of p_top.
create or replace function public.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_was text[];
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    delete from public.levee_parent_membership g where g.parent = p_parent and g.subject = p_subject returning g.declared_roles into v_was;
    if p_top = any (v_was) and not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and p_top = any (g.declared_roles)) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;
create or replace function public.levee_parent_membership_list() returns table (subject text, declared_roles text[], tenant_roles uuid[]) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_membership_parent(false));
  end $$;
-- p_subject a member of the pinned parent holding p_roles, leaving it a holder of p_top. Its turn was taken as the write was pinned.
create or replace function public.levee_parent_membership_grant(p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_membership_parent(true), p_subject, p_roles, p_tenant, p_top);
  end $$;
-- p_subject no longer a member of the pinned parent, its turn taken as it was pinned: false when it wasn't one.
create or replace function public.levee_parent_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_membership_parent(true), p_subject, p_top);
  end $$;
-- The calling member's own parents: only in a member's transaction at no partition and no parent.
create or replace function public.levee_parent_membership_mine() returns table (parent text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
  set search_path = public, pg_temp
  as $$ select g.parent, g.declared_roles, public.levee_tenant_roles_at(g.parent, g.tenant_roles) from public.levee_parent_membership g
        where coalesce(current_setting('levee.membered', true), '') = 'on'
          and coalesce(current_setting('levee.scope', true), '') = '' and not public.levee_platform()
          and coalesce(current_setting('levee.parent_member', true), '') = ''
          and g.subject = coalesce(current_setting('levee.subject', true), '')
        order by g.parent $$;
-- p_subject the first member of p_parent, holding p_top: from a platform write (the one that makes the parent's row), after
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
    insert into public.levee_parent_membership (parent, subject, declared_roles) values (v_parent, p_subject, array[p_top]);
    return v_parent;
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
create or replace function public.levee_parent_membership_admin_list(p_parent text) returns table (subject text, declared_roles text[], tenant_roles uuid[]) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_admin(p_parent, false));
  end $$;
create or replace function public.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_admin(p_parent, true), p_subject, p_roles, p_tenant, p_top);
  end $$;
create or replace function public.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_admin(p_parent, true), p_subject, p_top);
  end $$;
-- p_parent ended by the platform's write naming it (0.20.0): every member removed, the top role's last holder included,
-- then its clients revoked and its pending invitations ended where the modules keeping them are installed. Refused,
-- changing nothing, with what refused it: 'receipts', a credential receipt for a client at it still open; 'partitions',
-- a partition under it whose only holders of p_top were the parent's. The members go first, waiting for each write a
-- member of it is pinned to (which holds their row for share, then may change its partition's members): nothing it
-- takes after could be what such a write waits on. Then the mapping and every partition's members are held from
-- change (share mode, which a pin's own lock passes), so what's looked at stays as committed until this commits: a
-- partition moved, or its last direct owner removed counting the parent's, either committed before or waits.
create or replace function public.levee_parent_end(p_parent text, p_top text) returns table (o_refused text, o_detail text)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text := public.levee_parent_admin(p_parent, true);
  declare v_owners integer;
  declare v_unowned text;
  declare v_refused text;
  declare v_detail text;
  declare v_stale text;
  begin
    if coalesce(p_top, '') = '' then
      raise exception 'A parent is ended naming the top role' using errcode = '22023';
    end if;
    -- Each look after a lock reads what committed while it waited, which a transaction's one snapshot wouldn't.
    if current_setting('transaction_isolation') <> 'read committed' then
      raise exception 'A parent is ended in a transaction at read committed' using errcode = '25001';
    end if;
    -- By what's installed, never by what a Host composes: a module's rows of the parent outlive it where its part isn't.
    -- levee_parent_invitation is Levee.Invitations' table of a parent's invitations.
    select string_agg(m.module, ' and ') into v_stale from (values
        ('api_access', to_regclass('public.levee_registered_client') is not null and to_regprocedure('public.levee_parent_clients_end(text)') is null),
        ('invitations', to_regclass('public.levee_parent_invitation') is not null and to_regprocedure('public.levee_parent_invitations_end(text)') is null)
      ) m(module, stale) where m.stale;
    if v_stale is not null then
      raise exception 'Levee''s module % keeps rows of the parent % and is installed from before its version 4, so they would outlive it', v_stale, v_parent
        using errcode = '0A000', hint = 'Fix: as the schema''s owner, run this release''s LeveeSchema.Modules with ' || v_stale
          || ' among the modules (the Tool of a Host that composes it), then the runtime role''s grants (LeveeSchema.Grants).';
    end if;
    -- A block of its own, so a refusal takes back everything it changed and leaves the write's transaction usable.
    begin
      with ended as (delete from public.levee_parent_membership g where g.parent = v_parent returning g.declared_roles)
        select count(*) filter (where p_top = any (e.declared_roles)) into v_owners from ended e;
      -- Its roles go with it, before the tables are held, waiting for each write that holds one: a parent founded again
      -- under the key starts with none, and an id a partition's member still holds grants nothing anywhere.
      delete from public.levee_tenant_role r where r.parent = v_parent;
      lock table public.levee_scope_parent, public.levee_membership in share mode;
      if to_regprocedure('public.levee_parent_clients_end(text)') is not null then
        perform public.levee_parent_clients_end(v_parent);
      end if;
      if to_regprocedure('public.levee_parent_invitations_end(text)') is not null then
        perform public.levee_parent_invitations_end(v_parent);
      end if;
      -- A partition already without a holder through the parent loses none to this.
      if v_owners > 0 then
        select string_agg(t.partition, ', ' order by t.partition) into v_unowned from (
          select p.partition from public.levee_scope_parent p
            where p.parent = v_parent
              and not exists (select 1 from public.levee_membership m where m.partition = p.partition and p_top = any (m.declared_roles))
            order by p.partition limit 10) t;
        if v_unowned is not null then
          raise exception 'partitions' using errcode = 'LVP02', detail = v_unowned;
        end if;
      end if;
    exception when sqlstate 'LVP02' then
      get stacked diagnostics v_refused = message_text, v_detail = pg_exception_detail;
      return query select v_refused, v_detail;
      return;
    end;
    return query select null::text, null::text;
  end $$;
-- The directory (0.18.0): the parents Levee holds a member or a partition of, past p_after in key order, p_limit of them;
-- and each named parent's members, its first holders of p_top, and its partitions. The platform's to read alone.
create index if not exists levee_scope_parent_parent on public.levee_scope_parent (parent);
create or replace function public.levee_parent_directory_keys(p_after text, p_limit integer) returns table (parent text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
    end if;
    return query select k.parent from (
        (select distinct g.parent from public.levee_parent_membership g where p_after is null or g.parent > p_after order by g.parent limit p_limit)
        union
        (select distinct m.parent from public.levee_scope_parent m where p_after is null or m.parent > p_after order by m.parent limit p_limit)
      ) k order by k.parent limit p_limit;
  end $$;
create or replace function public.levee_parent_directory(p_parents text[], p_top text)
  returns table (parent text, members integer, owners text[], partitions integer)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
    end if;
    return query select k.parent,
        (select count(*)::integer from public.levee_parent_membership g where g.parent = k.parent),
        array(select g.subject from public.levee_parent_membership g where g.parent = k.parent and p_top = any (g.declared_roles) order by g.subject limit 10),
        (select count(*)::integer from public.levee_scope_parent m where m.parent = k.parent)
      from unnest(p_parents) k(parent);
  end $$;
revoke all on function public.levee_key_spelled(text, regtype, boolean) from public;
revoke all on function public.levee_parent_key(text) from public;
revoke all on function public.levee_parent_membership_turn(text) from public;
revoke all on function public.levee_membership_top_held(text, text) from public;
revoke all on function public.levee_membership_pin_inherited() from public;
revoke all on function public.levee_parent_membership_pin(text) from public;
revoke all on function public.levee_parent_membership_list() from public;
revoke all on function public.levee_parent_membership_grant(text, text[], uuid[], text) from public;
revoke all on function public.levee_parent_membership_revoke(text, text) from public;
revoke all on function public.levee_parent_membership_mine() from public;
revoke all on function public.levee_parent_membership_found(text, text, text) from public;
revoke all on function public.levee_parent_membership_parent(boolean) from public;
revoke all on function public.levee_parent_members_of(text) from public;
revoke all on function public.levee_parent_membership_set(text, text, text[], uuid[], text) from public;
revoke all on function public.levee_parent_membership_unset(text, text, text) from public;
revoke all on function public.levee_parent_admin(text, boolean) from public;
revoke all on function public.levee_parent_membership_admin_list(text) from public;
revoke all on function public.levee_parent_membership_admin_grant(text, text, text[], uuid[], text) from public;
revoke all on function public.levee_parent_membership_admin_revoke(text, text, text) from public;
revoke all on function public.levee_parent_directory_keys(text, integer) from public;
revoke all on function public.levee_parent_directory(text[], text) from public;
revoke all on function public.levee_parent_end(text, text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_membership_pin_inherited(), public.levee_parent_membership_pin(text), public.levee_parent_membership_list(), public.levee_parent_membership_grant(text, text[], uuid[], text), public.levee_parent_membership_revoke(text, text), public.levee_parent_membership_mine(), public.levee_parent_membership_found(text, text, text), public.levee_parent_membership_admin_list(text), public.levee_parent_membership_admin_grant(text, text, text[], uuid[], text), public.levee_parent_membership_admin_revoke(text, text, text), public.levee_parent_directory_keys(text, integer), public.levee_parent_directory(text[], text), public.levee_parent_end(text, text) to %I', public.levee_runtime());
  end if;
end $levee$;
-- Where the transaction's roles are homed: a partition's (and the parent its unit of work pinned, which its roles reach
-- too), or a member's at a parent's level, the parent's. Refused for the platform and every other transaction.
create or replace function public.levee_tenant_role_home(p_write boolean) returns table (o_partition text, o_parent text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() then
      raise exception 'A tenant''s role is a partition''s or a parent''s, never every scope''s' using errcode = '42501';
    end if;
    if public.levee_scope() <> '' then
      if p_write and current_setting('transaction_read_only') = 'on' then
        raise exception 'A tenant''s role is changed in a write' using errcode = '25006';
      end if;
      return query select split_part(public.levee_scope(), ':', 1), public.levee_parent();
      return;
    end if;
    return query select null::text, public.levee_parent_membership_parent(p_write);
  end $$;
-- The roles that may be granted here: at a partition, those homed there and at its parent; at a parent's level, its own.
create or replace function public.levee_tenant_role_list() returns table (id uuid, name text, access text[], parent boolean)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text;
  declare v_parent text;
  begin
    select h.o_partition, h.o_parent into v_partition, v_parent from public.levee_tenant_role_home(false) h;
    return query select r.id, r.name, r.access, r.parent is not null from public.levee_tenant_role r
      where (v_partition is not null and r.partition = v_partition) or r.parent = v_parent
      order by r.parent is null, r.name, r.id;
  end $$;
-- Of p_ids, the roles that may be granted here (p_own false), or that are homed here, at this level (p_own true): held
-- for share in a write, or for update where they're homed here, so the words read are the ones a change would replace.
create or replace function public.levee_tenant_role_resolve(p_ids uuid[], p_own boolean) returns table (id uuid, name text, access text[], parent boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text;
  declare v_parent text;
  begin
    select h.o_partition, h.o_parent into v_partition, v_parent from public.levee_tenant_role_home(false) h;
    if p_own and v_partition is not null then
      v_parent := null;
    end if;
    if current_setting('transaction_read_only') = 'on' then
      return query select r.id, r.name, r.access, r.parent is not null from public.levee_tenant_role r
        where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent);
    elsif p_own then
      return query select r.id, r.name, r.access, r.parent is not null from public.levee_tenant_role r
        where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent)
        order by r.id for update;
    else
      return query select r.id, r.name, r.access, r.parent is not null from public.levee_tenant_role r
        where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent)
        order by r.id for share;
    end if;
  end $$;
-- A role named p_name granting p_access, homed at the transaction's partition while it has no parent ('at_parent' where it
-- has one), or at the parent a member's write at its level is pinned to; 'taken' where its home has the name already.
-- A partition the unit of work found standalone takes the mapping's lock, shared, as the mapping's own change takes it
-- before any of its rows, and looks again: a first parent attached meanwhile either committed before or waits for this.
create or replace function public.levee_tenant_role_define(p_id uuid, p_name text, p_access text[]) returns text
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text;
  declare v_parent text;
  begin
    select h.o_partition, h.o_parent into v_partition, v_parent from public.levee_tenant_role_home(true) h;
    if p_id is null or coalesce(btrim(p_name), '') = '' or coalesce(cardinality(p_access), 0) = 0 then
      raise exception 'A tenant''s role is defined with an id, a name and its access' using errcode = '22023';
    end if;
    if v_partition is not null then
      if v_parent is not null then
        return 'at_parent';
      end if;
      perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || v_partition, 0));
      if exists (select 1 from public.levee_scope_parent p where p.partition = v_partition) then
        return 'at_parent';
      end if;
      v_parent := null;
    end if;
    if public.levee_tenant_role_named(v_partition, v_parent, p_name, null) then
      return 'taken';
    end if;
    insert into public.levee_tenant_role (id, parent, partition, name, access)
      values (p_id, v_parent, v_partition, p_name, array(select distinct a from unnest(p_access) a order by a));
    perform public.levee_tenant_role_changed(v_parent);
    return null;
  end $$;
-- p_id renamed p_name and granting p_access, where it's homed at this level ('unknown' where it isn't; 'taken' where
-- another role there has the name).
create or replace function public.levee_tenant_role_edit(p_id uuid, p_name text, p_access text[]) returns text
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text;
  declare v_parent text;
  begin
    select h.o_partition, h.o_parent into v_partition, v_parent from public.levee_tenant_role_home(true) h;
    if coalesce(btrim(p_name), '') = '' or coalesce(cardinality(p_access), 0) = 0 then
      raise exception 'A tenant''s role is given a name and its access' using errcode = '22023';
    end if;
    if v_partition is not null then
      v_parent := null;
    end if;
    perform 1 from public.levee_tenant_role r where r.id = p_id and (r.partition = v_partition or r.parent = v_parent) for update;
    if not found then
      return 'unknown';
    end if;
    if public.levee_tenant_role_named(v_partition, v_parent, p_name, p_id) then
      return 'taken';
    end if;
    update public.levee_tenant_role r set name = p_name, access = array(select distinct a from unnest(p_access) a order by a) where r.id = p_id;
    perform public.levee_tenant_role_changed(v_parent);
    return null;
  end $$;
-- p_id removed, where it's homed at this level ('unknown' where it isn't): refused ('held') while a member it reaches
-- holds it, or a pending invitation there names it. Its row held first, so a grant of it either committed before (and
-- is seen) or waits, and then finds it gone.
create or replace function public.levee_tenant_role_delete(p_id uuid) returns text
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text;
  declare v_parent text;
  begin
    select h.o_partition, h.o_parent into v_partition, v_parent from public.levee_tenant_role_home(true) h;
    if v_partition is not null then
      v_parent := null;
    end if;
    perform 1 from public.levee_tenant_role r where r.id = p_id and (r.partition = v_partition or r.parent = v_parent) for update;
    if not found then
      return 'unknown';
    end if;
    if exists (select 1 from public.levee_membership m where m.partition = v_partition and p_id = any (m.tenant_roles))
      or exists (select 1 from public.levee_parent_membership g where g.parent = v_parent and p_id = any (g.tenant_roles))
      or exists (select 1 from public.levee_scope_parent s join public.levee_membership m on m.partition = s.partition
                 where s.parent = v_parent and p_id = any (m.tenant_roles)) then
      return 'held';
    end if;
    -- A branch of its own: a call naming a function that isn't there fails as it's planned, whatever guards it in one expression.
    if to_regprocedure('public.levee_tenant_role_invited(uuid, text, text)') is not null then
      if public.levee_tenant_role_invited(p_id, v_parent, v_partition) then
        return 'held';
      end if;
    end if;
    delete from public.levee_tenant_role r where r.id = p_id;
    perform public.levee_tenant_role_changed(v_parent);
    return null;
  end $$;
-- p_parent's roles, named by the platform's transaction.
create or replace function public.levee_tenant_role_admin_list(p_parent text) returns table (id uuid, name text, access text[], parent boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text := public.levee_parent_admin(p_parent, false);
  begin
    return query select r.id, r.name, r.access, true from public.levee_tenant_role r where r.parent = v_parent order by r.name, r.id;
  end $$;
-- Of p_ids, p_parent's roles, named by the platform's transaction: a write takes the parent's turn and holds each for share.
create or replace function public.levee_tenant_role_admin_resolve(p_parent text, p_ids uuid[]) returns table (id uuid, name text, access text[], parent boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_write boolean := current_setting('transaction_read_only') <> 'on';
  declare v_parent text := public.levee_parent_admin(p_parent, v_write);
  begin
    if v_write then
      return query select r.id, r.name, r.access, true from public.levee_tenant_role r
        where r.id = any (coalesce(p_ids, '{}')) and r.parent = v_parent order by r.id for share;
    else
      return query select r.id, r.name, r.access, true from public.levee_tenant_role r where r.id = any (coalesce(p_ids, '{}')) and r.parent = v_parent;
    end if;
  end $$;
-- Whether a role other than p_except at the home has p_name, one change of the home's names at a time until the
-- transaction ends.
create or replace function public.levee_tenant_role_named(p_partition text, p_parent text, p_name text, p_except uuid) returns boolean
  language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_tenant_role:' || coalesce(p_parent, '') || ':' || coalesce(p_partition, ''), 0));
    return exists (select 1 from public.levee_tenant_role r
      where r.name = p_name and r.id is distinct from p_except and (r.partition = p_partition or r.parent = p_parent));
  end $$;
-- A parent's role reaches every partition under it, so every kept read moves on, as a parent's grant moves it; a
-- partition's is its own write's.
create or replace function public.levee_tenant_role_changed(p_parent text) returns void
  language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    if p_parent is not null and to_regprocedure('public.levee_read_generation_count(text)') is not null then
      perform public.levee_read_generation_count('');
    end if;
  end $$;
revoke all on function public.levee_tenant_role_home(boolean) from public;
revoke all on function public.levee_tenant_role_named(text, text, text, uuid) from public;
revoke all on function public.levee_tenant_role_changed(text) from public;
revoke all on function public.levee_tenant_role_list() from public;
revoke all on function public.levee_tenant_role_resolve(uuid[], boolean) from public;
revoke all on function public.levee_tenant_role_define(uuid, text, text[]) from public;
revoke all on function public.levee_tenant_role_edit(uuid, text, text[]) from public;
revoke all on function public.levee_tenant_role_delete(uuid) from public;
revoke all on function public.levee_tenant_role_admin_list(text) from public;
revoke all on function public.levee_tenant_role_admin_resolve(text, uuid[]) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_tenant_role_list(), public.levee_tenant_role_resolve(uuid[], boolean), public.levee_tenant_role_define(uuid, text, text[]), public.levee_tenant_role_edit(uuid, text, text[]), public.levee_tenant_role_delete(uuid), public.levee_tenant_role_admin_list(text), public.levee_tenant_role_admin_resolve(text, uuid[]) to %I', public.levee_runtime());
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
      || convert_to(p_name, 'UTF8') || decode('00', 'hex') || convert_to(p_where, 'UTF8') || decode('00', 'hex')
      || convert_to(v_scope, 'UTF8') || decode('00', 'hex') || p_value)), 'hex'), p_limit, p_window);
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
create table if not exists public.levee_kept_token (
  account bytea not null check (octet_length(account) = 32),
  request bytea not null check (octet_length(request) in (0, 32)),
  token uuid not null,
  primary key (account, request)
);
revoke all on public.levee_kept_token from public;
create or replace function public.levee_kept_tokens(p_account bytea, p_request bytea) returns uuid[]
  language sql stable security definer set search_path = public, pg_temp
  as $$ select array[
    coalesce((select token from public.levee_kept_token where account = p_account and request = ''::bytea), '00000000-0000-0000-0000-000000000000'::uuid),
    coalesce((select token from public.levee_kept_token where account = p_account and request = p_request), '00000000-0000-0000-0000-000000000000'::uuid)] $$;
create or replace function public.levee_kept_forget(p_account bytea, p_request bytea) returns void
  language sql volatile security definer set search_path = public, pg_temp
  as $$ insert into public.levee_kept_token (account, request, token) values (p_account, coalesce(p_request, ''::bytea), gen_random_uuid())
    on conflict (account, request) do update set token = excluded.token $$;
create or replace function public.levee_kept_refresh(p_account bytea, p_request bytea, p_seen_account uuid, p_seen_request uuid) returns uuid
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  declare
    fresh uuid := gen_random_uuid();
    zero constant uuid := '00000000-0000-0000-0000-000000000000';
  begin
    -- Never waits on a token another transaction holds (the operation's own forget, uncommitted): it's moving, so
    -- nothing is refreshed. The rows locked as they're read, so a forget committing meanwhile is seen or waits.
    perform set_config('lock_timeout', '1', true);
    perform 1 from public.levee_kept_token where account = p_account and request in (''::bytea, p_request) for update nowait;
    if coalesce((select token from public.levee_kept_token where account = p_account and request = ''::bytea), zero) <> p_seen_account
       or coalesce((select token from public.levee_kept_token where account = p_account and request = p_request), zero) <> p_seen_request then
      return null;
    end if;
    insert into public.levee_kept_token (account, request, token) values (p_account, p_request, fresh)
      on conflict (account, request) do update set token = excluded.token
      where levee_kept_token.token = p_seen_request;
    if not found then
      return null;
    end if;
    return fresh;
  exception when lock_not_available then
    return null;
  end $$;
revoke all on function public.levee_kept_tokens(bytea, bytea), public.levee_kept_forget(bytea, bytea), public.levee_kept_refresh(bytea, bytea, uuid, uuid) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_kept_tokens(bytea, bytea), public.levee_kept_forget(bytea, bytea), public.levee_kept_refresh(bytea, bytea, uuid, uuid) to %I', public.levee_runtime());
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
      select p.oid, p.polrelid, p.polrelid::regclass::text as relation, p.polname::text as name, p.polcmd,
        pg_catalog.pg_get_expr(p.polqual, p.polrelid) as qual, pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as checked,
        a.attname::text as column_name, pg_catalog.quote_ident(a.attname) as printed, pg_catalog.format_type(a.atttypid, a.atttypmod) as type,
        a.atttypid in ('text'::regtype, 'character varying'::regtype) as spelled, a.atttypid = 'character varying'::regtype as varying,
        a.atttypid = 'uuid'::regtype as guid, a.atttypid in ('smallint'::regtype, 'integer'::regtype, 'bigint'::regtype) as whole,
        a.atttypid in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) as keyed,
        array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
          and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) as functions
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
        when v.qual like E'%split\\_part(%' then $k$NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text)$k$
        else $k$NULLIF(levee_scope(), ''::text)$k$ end;
      -- A column of no key's type is no key in one spelling: left for the start to name the type it moves to.
      continue when v.checked is distinct from case when v.polcmd = '*' then v.qual end
        or (v.name = 'levee_partition_read' and v_key not like E'%split\\_part(%') or not v.keyed;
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
        continue when v_rest is null or (v_rest <> v_key and coalesce(v_cast, '') !~ E'^character varying(\\([0-9]+\\))?$');
      elsif v.guid and v.name = 'levee_scope' and v.qual = '(levee_platform() OR ((' || v.printed || ')::text = ' || $k$NULLIF(levee_scope(), ''::text)$k$ || '))' then
        null;
      elsif v.whole then
        continue when v_rest is null or v_rest not in ('(' || v_key || ')::smallint', '(' || v_key || ')::integer', '(' || v_key || ')::bigint');
      else
        continue when v_rest is distinct from '(' || v_key || ')::' || v.type;
      end if;
      -- Its table locked, as altering its policy locks it, and the policy read again: an owner's change committed since stays.
      execute format('lock table only %s in access exclusive mode', v.polrelid::regclass);
      continue when not exists (select 1 from pg_catalog.pg_policy p where p.oid = v.oid and p.polrelid = v.polrelid and p.polname = v.name
        and p.polcmd = v.polcmd and p.polpermissive and p.polroles = '{0}'::oid[]
        and pg_catalog.pg_get_expr(p.polqual, p.polrelid) is not distinct from v.qual
        and pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) is not distinct from v.checked
        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
        and array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
              and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) = v.functions);
      if v.name = 'levee_parent_read' then
        execute format('alter policy %1$I on %2$s using ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(public.levee_parent(), '''')) collate pg_catalog."C")', v.name, v.polrelid::regclass, v.column_name);
      elsif v_key like E'%split\\_part(%' and v.name = 'levee_partition_read' then
        execute format('alter policy %1$I on %2$s using ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), '':'', 1), '''')) collate pg_catalog."C")', v.name, v.polrelid::regclass, v.column_name);
      elsif v_key like E'%split\\_part(%' then
        execute format('alter policy %1$I on %2$s using ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), '':'', 1), '''')) collate pg_catalog."C") with check ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), '':'', 1), '''')) collate pg_catalog."C")', v.name, v.polrelid::regclass, v.column_name);
      else
        execute format('alter policy %1$I on %2$s using ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(public.levee_scope(), '''')) collate pg_catalog."C") with check ((select public.levee_platform()) or (%3$I)::text operator(pg_catalog.=) (select nullif(public.levee_scope(), '''')) collate pg_catalog."C")', v.name, v.polrelid::regclass, v.column_name);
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
-- What policy p_policy is moved to, using and check (null where its check is left as it is), or nothing where it isn't
-- exactly a policy of Levee's as an earlier release wrote it.
create or replace function public.levee_policy_read_once(p_policy oid, out o_using text, out o_check text) language plpgsql stable
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
  declare v record;
  declare v_owner text;
  declare v_command "char";
  declare v_platform oid := 'public.levee_platform()'::regprocedure::oid;
  begin
    select p.polrelid, p.polname::text as name, p.polcmd, p.polpermissive, p.polroles, p.polroles = '{0}'::oid[] as public,
      pg_catalog.pg_get_expr(p.polqual, p.polrelid) as qual, pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as checked,
      a.attname::text as column_name, pg_catalog.quote_ident(a.attname) as printed, a.atttypid = 'pg_catalog.text'::regtype as spelled,
      array(select distinct d.refobjsubid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
        and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 order by 1) as columns,
      array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
        and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) as functions,
      -- Nothing of the app's: an operator, a cast, a type or a collation of its own can print as Postgres's.
      not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
        and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid))) as plain
    into v
    from pg_catalog.pg_policy p
    left join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.atttypid in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype)
      and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass
        and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
    where p.oid = p_policy;
    if not found or not v.plain then
      return;
    end if;
    -- Levee's records' holder reads, to the runtime role its grants named alone.
    if v.name = 'levee_holder_reads' then
      -- A statement of its own: Postgres resolves every function an expression names before any of it runs.
      if to_regprocedure('public.levee_runtime()') is null then
        return;
      end if;
      if v.polcmd = 'r' and not v.polpermissive and v.checked is null and v.polroles = array[to_regrole(public.levee_runtime())::oid]
        and v.polrelid in (select r from unnest(array['public.levee_audit', 'public.levee_audit_aggregate', 'public.levee_audit_part', 'public.levee_billed_send', 'public.levee_once']) t, pg_catalog.to_regclass(t) r where r is not null)
        and v.functions = array(select f from unnest(array['public.levee_holder()'::regprocedure::oid, 'public.levee_holders_any()'::regprocedure::oid]) f order by 1)
        and v.qual = $k$(levee_holders_any() OR ((NOT every_holder) AND (COALESCE(holder, ''::text) = ANY (ARRAY[''::text, levee_holder()]))))$k$ then
        o_using := $t$(select public.levee_holders_any()) or (not every_holder and coalesce(holder, '') in ('', (select public.levee_holder())))$t$;
      end if;
      return;
    end if;
    -- An app's table: what an installer of 0.15.0 to 0.17.2 wrote, to every role, its check its using where it has one.
    v_command := case when v.name in ('levee_partition_read', 'levee_parent_read') then 'r' else '*' end;
    if not v.public or v.polpermissive is distinct from (v.name <> 'levee_holder') or v.polcmd is distinct from v_command
      or v.checked is distinct from (case when v_command = '*' then v.qual end)
      or v.polrelid in (select r from unnest(array['public.levee_audit', 'public.levee_audit_aggregate', 'public.levee_audit_part']) t, pg_catalog.to_regclass(t) r where r is not null) then
      return;
    end if;
    v_owner := case when v.spelled then v.printed else '(' || v.printed || ')::text' end;
    o_using := case
      when v.name in ('levee_partition_write', 'levee_parent_write', 'levee_shared_write', 'levee_platform_only') then
        case when cardinality(v.columns) = 0 and v.functions = array[v_platform] and v.qual = 'levee_platform()' then $t$(select public.levee_platform())$t$ end
      when v.column_name is null then null
      when v.name = 'levee_holder' then
        case when v.functions = array(select f from unnest(array['public.levee_holder()'::regprocedure::oid,
            'public.levee_holders_any()'::regprocedure::oid]) f order by 1)
          and v.qual = '(levee_holders_any() OR (' || v.printed || ' IS NULL) OR (' || v_owner || $k$ = (NULLIF(levee_holder(), ''::text) COLLATE "C")))$k$
          then format($t$(select public.levee_holders_any()) or %1$I is null or (%1$I)::text operator(pg_catalog.=) (select nullif(public.levee_holder(), '')) collate pg_catalog."C"$t$, v.column_name) end
      when v.name = 'levee_parent_read' then
        case when v.functions = array(select f from unnest(array[v_platform, 'public.levee_parent()'::regprocedure::oid]) f order by 1)
          and v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(( SELECT levee_parent() AS levee_parent), ''::text) COLLATE "C")))$k$
          then format($t$(select public.levee_platform()) or (%1$I)::text operator(pg_catalog.=) (select nullif(public.levee_parent(), '')) collate pg_catalog."C"$t$, v.column_name) end
      when v.name not in ('levee_scope', 'levee_partition_read')
        or v.functions <> array(select f from unnest(array[v_platform, 'public.levee_scope()'::regprocedure::oid]) f order by 1) then null
      when v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text) COLLATE "C")))$k$ then
        format($t$(select public.levee_platform()) or (%1$I)::text operator(pg_catalog.=) (select nullif(split_part(public.levee_scope(), ':', 1), '')) collate pg_catalog."C"$t$, v.column_name)
      when v.name = 'levee_scope' and v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(levee_scope(), ''::text) COLLATE "C")))$k$ then
        format($t$(select public.levee_platform()) or (%1$I)::text operator(pg_catalog.=) (select nullif(public.levee_scope(), '')) collate pg_catalog."C"$t$, v.column_name)
    end;
    o_check := case when v.polcmd = '*' then o_using end;
  end $$;
-- Every policy levee_policy_read_once moves, moved: its table locked first, as altering its policy locks it, and the
-- policy read again, so what's moved is what's there now. Answers how many.
create or replace function public.levee_policies_read_once() returns integer language plpgsql volatile
  set search_path = public, pg_temp set quote_all_identifiers = off
  as $$
  declare v record;
  declare v_moved integer := 0;
  declare v_using text;
  declare v_check text;
  begin
    for v in
      select p.oid, p.polrelid, p.polname::text as name from pg_catalog.pg_policy p
      where p.polname in ('levee_scope', 'levee_partition_read', 'levee_parent_read', 'levee_partition_write', 'levee_parent_write',
          'levee_shared_write', 'levee_platform_only', 'levee_holder', 'levee_holder_reads')
        and (select o.o_using from public.levee_policy_read_once(p.oid) o) is not null
      order by p.polrelid::regclass::text, 3
    loop
      -- Its table by oid, alone (not a partitioned table's partitions); then the same policy, of the same name, on it.
      execute format('lock table only %s in access exclusive mode', v.polrelid::regclass);
      continue when not exists (select 1 from pg_catalog.pg_policy p where p.oid = v.oid and p.polrelid = v.polrelid and p.polname = v.name);
      select o.o_using, o.o_check into v_using, v_check from public.levee_policy_read_once(v.oid) o;
      continue when v_using is null;
      execute format('alter policy %I on %s using (%s)', v.name, v.polrelid::regclass, v_using)
        || coalesce(' with check (' || v_check || ')', '');
      v_moved := v_moved + 1;
    end loop;
    return v_moved;
  end $$;
revoke all on function public.levee_policy_read_once(oid), public.levee_policies_read_once() from public;
do $levee$ begin perform public.levee_policies_read_once(); end $levee$;
create table if not exists public.levee_module (
  name text primary key check (name ~ '^[a-z][a-z0-9_]{0,62}$'),
  version integer not null check (version > 0),
  installed_at timestamptz not null default now()
);
create table if not exists public.levee_module_function (
  module text not null references public.levee_module (name),
  role text not null check (role in ('runtime', 'drain')),
  function text not null check (function <> ''),
  primary key (module, role, function)
);
create table if not exists public.levee_module_table (
  module text not null references public.levee_module (name),
  role text not null check (role = 'drain'),
  relation text not null check (relation <> ''),
  privileges text[] not null check (cardinality(privileges) > 0 and privileges <@ array['SELECT', 'INSERT', 'UPDATE', 'DELETE']),
  primary key (module, role, relation)
);
revoke all on table public.levee_module, public.levee_module_function, public.levee_module_table from public;
create or replace function public.levee_module_version(p_name text) returns integer language sql stable security definer
  set search_path = public, pg_temp
  as $$ select m.version from public.levee_module m where m.name = p_name $$;
revoke all on function public.levee_module_version(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_module_version(text) to %I', public.levee_runtime());
  end if;
end $levee$;
do $levee$
declare installed int := 0;
begin
  if to_regclass('public.oxbow_migration') is not null then
    execute 'select coalesce(max(version), 0) from public.oxbow_migration' into installed;
  elsif to_regclass('public.oxbow_job') is not null then
    raise exception using message = 'Oxbow''s queue public.oxbow_job is there, but public.oxbow_migration, where Oxbow records its schema version, isn''t, so no migration can tell what it''s to apply. Fix: as the owner, restore public.oxbow_migration with a row for each version the queue''s tables are at, then apply Oxbow''s migrations past it and the grants again.';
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
  if installed < 4 then
    -- Oxbow schema version 4
    execute $oxbow$-- SQL insert, cancel and retry: the client's InsertAsync, CancelAsync and RetryAsync for one job, in the caller's
-- transaction, wake-ups included. They run with the caller's privileges, row-level security and triggers, so EXECUTE
-- lets no role do anything it couldn't already do to the job table. Tests hold each to the client's statements.

-- The client's defaults as if the args type declared none, except max_attempts, whose default is the client's
-- OxbowOptions.MaxAttempts. No unique key, sequence, batch or encryption: those are built in .NET.
CREATE FUNCTION public.oxbow_job_insert(
    kind text,
    args jsonb,
    max_attempts integer,
    queue text DEFAULT 'default',
    priority integer DEFAULT 1,
    scheduled_at timestamptz DEFAULT NULL,
    tags text[] DEFAULT '{}',
    metadata jsonb DEFAULT '{}',
    partition_key text DEFAULT NULL)
RETURNS bigint
LANGUAGE plpgsql
SET search_path = pg_catalog, pg_temp
AS $$
#variable_conflict use_variable
DECLARE
    tag text;
    new_id bigint;
    new_state text;
    new_queue text;
BEGIN
    IF kind IS NULL OR kind ~ '^[[:space:]]*$' OR char_length(kind) >= 128 THEN
        RAISE EXCEPTION 'Job kind ''%'' must be 1 to 127 characters and not blank.', kind USING ERRCODE = 'invalid_parameter_value';
    END IF;
    -- An encrypted envelope is a JSON string, and SQL can't encrypt.
    IF jsonb_typeof(args) IS DISTINCT FROM 'object' THEN
        RAISE EXCEPTION 'Args must be a JSON object.' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF max_attempts IS NULL OR max_attempts NOT BETWEEN 1 AND 32767 THEN
        RAISE EXCEPTION 'MaxAttempts must be between 1 and 32767.' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF queue IS NULL OR queue ~ '^[[:space:]]*$' OR char_length(queue) >= 128 OR queue = '*' THEN
        RAISE EXCEPTION 'Queue name ''%'' must be 1 to 127 characters and not blank.', queue USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF priority IS NULL OR priority NOT BETWEEN 1 AND 4 THEN
        RAISE EXCEPTION 'Priority must be between 1 and 4.' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF tags IS NULL OR array_ndims(tags) > 1 THEN
        RAISE EXCEPTION 'Tags must be a one-dimensional array.' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    FOREACH tag IN ARRAY tags LOOP
        IF tag IS NULL OR char_length(tag) > 255 OR tag !~ E'^\\w[\\w\\-]+\\w$' THEN
            RAISE EXCEPTION E'Tag \'%\' must match ^\\w[\\w\\-]+\\w$ and be at most 255 characters.', tag USING ERRCODE = 'invalid_parameter_value';
        END IF;
    END LOOP;
    IF jsonb_typeof(metadata) IS DISTINCT FROM 'object' THEN
        RAISE EXCEPTION 'Metadata must be a JSON object.' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF char_length(partition_key) NOT BETWEEN 1 AND 255 THEN
        RAISE EXCEPTION 'PartitionKey must be 1 to 255 characters; got %.', char_length(partition_key) USING ERRCODE = 'invalid_parameter_value';
    END IF;

    -- Classified by the clock at the call, as the client classifies by its clock when it prepares the insert.
    INSERT INTO public.oxbow_job AS j (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state, tags, partition_key)
    VALUES (
        args, kind, max_attempts, metadata, priority, queue, coalesce(scheduled_at, now()),
        CASE WHEN scheduled_at > clock_timestamp() THEN 'scheduled' ELSE 'available' END::public.oxbow_job_state,
        tags::varchar(255)[], partition_key)
    RETURNING j.id, j.state::text, j.queue INTO new_id, new_state, new_queue;

    -- What was stored, which a trigger may have changed, or skipped (no row, no id).
    IF new_state = 'available' THEN
        PERFORM pg_notify('public.oxbow_insert', json_build_object('queue', new_queue)::text);
    END IF;
    RETURN new_id;
END
$$;

-- What the job was: 'waiting' (now cancelled), 'running' (its producer cancels the attempt), 'finished' (left as it
-- was), or NULL for no such job, or one whose change a trigger skipped.
CREATE FUNCTION public.oxbow_job_cancel(job_id bigint)
RETURNS text
LANGUAGE plpgsql
SET search_path = pg_catalog, pg_temp
AS $$
DECLARE
    found_job record;
    cancelled_queue text;
BEGIN
    SELECT j.state::text AS state, j.finalized_at, j.queue, j.sequence_key INTO found_job
    FROM public.oxbow_job AS j
    WHERE j.id = job_id
    FOR NO KEY UPDATE;
    IF NOT FOUND THEN
        RETURN NULL;
    END IF;
    IF found_job.state IN ('cancelled', 'completed', 'discarded') OR found_job.finalized_at IS NOT NULL THEN
        RETURN 'finished';
    END IF;

    UPDATE public.oxbow_job AS j
    SET state = CASE WHEN j.state = 'running' THEN j.state ELSE 'cancelled' END,
        finalized_at = CASE WHEN j.state = 'running' THEN j.finalized_at ELSE now() END,
        metadata = jsonb_set(j.metadata, '{cancel_attempted_at}', to_jsonb(now()), true)
    WHERE j.id = job_id
    RETURNING j.queue INTO cancelled_queue;
    -- A trigger skipped the change.
    IF cancelled_queue IS NULL THEN
        RETURN NULL;
    END IF;

    PERFORM pg_notify('public.oxbow_control',
        json_build_object('action', 'cancel', 'job_id', job_id, 'queue', cancelled_queue)::text);
    IF found_job.state = 'running' THEN
        RETURN 'running';
    END IF;

    -- The client promotes the sequence's next job itself; from the caller's transaction, the leader does once it commits.
    IF found_job.sequence_key IS NOT NULL THEN
        PERFORM pg_notify('public.oxbow_sequence', found_job.sequence_key);
    END IF;
    RETURN 'waiting';
END
$$;

-- 'retried', or why not: 'running', 'waiting' (available and due already), 'duplicate' (another live job holds its
-- unique key, where the client throws), 'spent' (at the smallint ceiling of attempts), or NULL for no such job, or one
-- whose change a trigger skipped.
CREATE FUNCTION public.oxbow_job_retry(job_id bigint)
RETURNS text
LANGUAGE plpgsql
SET search_path = pg_catalog, pg_temp
AS $$
DECLARE
    found_job record;
    retried_state text;
    retried_queue text;
    conflict text;
BEGIN
    SELECT j.state::text AS state, j.scheduled_at, j.attempt, j.queue, j.sequence_key INTO found_job
    FROM public.oxbow_job AS j
    WHERE j.id = job_id
    FOR NO KEY UPDATE;
    IF NOT FOUND THEN
        RETURN NULL;
    END IF;
    IF found_job.state = 'running' THEN
        RETURN 'running';
    END IF;
    -- An available job left as it is stays locked until the caller commits, and a fetch meanwhile skips it.
    IF found_job.state = 'available' AND (found_job.scheduled_at < now() OR found_job.attempt >= 32767) THEN
        PERFORM pg_notify('public.oxbow_insert', json_build_object('queue', found_job.queue)::text);
    END IF;
    IF found_job.state = 'available' AND found_job.scheduled_at < now() THEN
        RETURN 'waiting';
    END IF;
    -- Its next fetch would overflow attempt.
    IF found_job.attempt >= 32767 THEN
        RETURN 'spent';
    END IF;

    BEGIN
        UPDATE public.oxbow_job AS j
        SET state = CASE
                WHEN j.sequence_key IS NOT NULL AND j.state IN ('cancelled', 'completed', 'discarded', 'pending')
                THEN 'pending'::public.oxbow_job_state
                ELSE 'available'::public.oxbow_job_state
            END,
            max_attempts = greatest(j.max_attempts, j.attempt + 1),
            finalized_at = NULL,
            metadata = j.metadata - 'cancel_attempted_at',
            scheduled_at = now()
        WHERE j.id = job_id
        RETURNING j.state::text, j.queue INTO retried_state, retried_queue;
    EXCEPTION WHEN unique_violation THEN
        GET STACKED DIAGNOSTICS conflict = CONSTRAINT_NAME;
        -- Postgres truncates identifiers to 63 bytes; prefixes are ASCII.
        IF conflict = left('oxbow_job_unique_idx', 63) THEN
            RETURN 'duplicate';
        END IF;
        RAISE;
    END;

    -- What was stored, which a trigger may have changed, or skipped.
    IF retried_state IS NULL THEN
        RETURN NULL;
    END IF;
    IF retried_state = 'available' THEN
        PERFORM pg_notify('public.oxbow_insert', json_build_object('queue', retried_queue)::text);
    ELSIF retried_state = 'pending' THEN
        PERFORM pg_notify('public.oxbow_sequence', found_job.sequence_key);
    END IF;
    RETURN 'retried';
END
$$;

-- Postgres grants EXECUTE on a new function to PUBLIC.
REVOKE ALL ON FUNCTION public.oxbow_job_insert(text, jsonb, integer, text, integer, timestamptz, text[], jsonb, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.oxbow_job_cancel(bigint) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.oxbow_job_retry(bigint) FROM PUBLIC;

INSERT INTO public.oxbow_migration (version) VALUES (4);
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
