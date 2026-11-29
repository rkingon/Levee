do $levee$
declare r record;
declare t regclass;
declare residue text;
declare reached text;
declare belongs text;
begin
  -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
  -- in any ACL: the runtime role belongs to none.
  select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
  where m.member = 'app'::regrole;
  if belongs is not null then
    raise exception 'app belongs to %, and holds whatever that holds', belongs
      using hint = 'Revoke each from app: the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- Exactly what the role holds, wherever it is: by table or column, and the defaults that would grant it more.
  for r in select distinct held.rel from (
             select c.oid::regclass as rel, (aclexplode(c.relacl)).grantee from pg_class c where c.relacl is not null
             union all
             select a.attrelid::regclass, (aclexplode(a.attacl)).grantee from pg_attribute a where a.attacl is not null
           ) held where held.grantee = 'app'::regrole loop
    begin
      execute format('revoke all on %s from app', r.rel);
    exception when insufficient_privilege then null;
    end;
  end loop;
  for r in select distinct o.rolname as grantor, n.nspname, d.defaclobjtype from pg_default_acl d
           join pg_roles o on o.oid = d.defaclrole
           left join pg_namespace n on n.oid = d.defaclnamespace
           cross join lateral aclexplode(d.defaclacl) g
           where g.grantee = 'app'::regrole and pg_has_role(d.defaclrole, 'member') loop
    execute format('alter default privileges for role %I %s revoke all on %s from app', r.grantor,
      case when r.nspname is null then '' else format('in schema %I', r.nspname) end,
      case r.defaclobjtype when 'r' then 'tables' when 'S' then 'sequences' when 'f' then 'functions' when 'T' then 'types' else 'schemas' end);
  end loop;
  -- What another role granted, this one can't take back: named, so whoever granted it does.
  select string_agg(what, ', ') into residue from (
    select distinct held.rel::text || ' (granted by ' || (held.acl).grantor::regrole || ')' as what from (
      select c.oid::regclass as rel, aclexplode(c.relacl) as acl from pg_class c where c.relacl is not null
      union all
      select a.attrelid::regclass, aclexplode(a.attacl) from pg_attribute a where a.attacl is not null
    ) held where (held.acl).grantee = 'app'::regrole
    union
    select distinct 'default privileges of ' || d.defaclrole::regrole from pg_default_acl d cross join lateral aclexplode(d.defaclacl) g
    where g.grantee = 'app'::regrole) held;
  if residue is not null then
    raise exception 'Levee can''t reset app to its allow-list: it still holds %', residue
      using hint = 'Run, as the role that granted each: revoke all on <table> from app; or alter default privileges revoke ... from app. Then run Levee''s grants again.';
  end if;
  execute 'grant usage on schema public to app';
  execute 'grant execute on function public.levee_scope(), public.levee_platform() to app';
  execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb) to app';
  -- An installation from before alpha.5 audits no aggregates until the owner upgrades it (LeveeSchema.Upgrade).
  if to_regprocedure('public.levee_audit_write(uuid, text, text, text, jsonb, jsonb)') is not null then
    execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb) to app';
  end if;
  if to_regprocedure('public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null then
    execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to app';
  end if;
  -- An installation from before alpha.3 has no idempotency keys until the owner adds them (LeveeSchema.Upgrade).
  if to_regprocedure('public.levee_idempotency_claim(text, text, text, bytea, boolean)') is not null then
    execute 'grant execute on function public.levee_idempotency_claim(text, text, text, bytea, boolean), '
      || 'public.levee_idempotency_complete(text, text, text, text, interval) to app';
  end if;
  -- An installation from before alpha.5 keeps no process's keys until the owner upgrades it.
  if to_regprocedure('public.levee_idempotency_sweep_processes(regclass)') is not null then
    execute 'grant execute on function public.levee_idempotency_complete(text, text, text, text), '
      || 'public.levee_idempotency_sweep_processes(regclass) to app';
  end if;
  execute $ddl$create or replace function public.levee_runtime() returns text language sql immutable as $body$ select 'app' $body$$ddl$;
  execute $ddl$create or replace function public.levee_runtime_sequences(t regclass) returns void language plpgsql as $body$
    declare s regclass;
    begin
      for s in select d.objid::regclass from pg_depend d join pg_class c on c.oid = d.objid
               where c.relkind = 'S' and d.refobjid = t and d.deptype in ('a', 'i') loop
        execute format('grant usage, select on sequence %s to %I', s, public.levee_runtime());
      end loop;
    end $body$$ddl$;
  -- This installation's policies only: each reads this schema's functions, so another installation's tables (and its
  -- audit) stay its own role's.
  for t in select distinct p.polrelid::regclass from pg_policy p
           join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
           where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write')
             and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure) loop
    execute format('grant usage on schema %I to app', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = t));
    execute format(case when t in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part')) then 'grant select on %s to app'
                        else 'grant select, insert, update, delete on %s to app' end, t);
    perform public.levee_runtime_sequences(t);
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
      and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
  )
  select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
  join pg_namespace s on s.oid = c.relnamespace
  where c.relkind in ('r', 'p', 'v', 'm', 'f') and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
    -- An extension's own relations (PostGIS's spatial_ref_sys, granted to PUBLIC) are the extension's, not the app's.
    and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
    and (pg_has_role('app', c.relowner, 'member')
      or exists (select 1 from held h
        where h.oid = c.oid and (h.grantee = 0 or pg_has_role('app', h.grantee, 'member'))
          and h.privilege_type <> all (case
            -- Its audit: read, and added to through levee_audit_write alone.
            when c.oid in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part')) then array['SELECT']
            -- Its own tables: what row-level security holds (truncate, say, empties every scope's rows).
            when c.oid in (select oid from ours) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
            -- Another's: nothing.
            else array[]::text[] end)));
  if reached is not null then
    raise exception 'app reaches more than this installation''s tables allow: %', reached
      using hint = 'It reaches them through a role it belongs to, or PUBLIC: revoke that role from app (or the grant from it). Then run Levee''s grants again.';
  end if;

end $levee$;
