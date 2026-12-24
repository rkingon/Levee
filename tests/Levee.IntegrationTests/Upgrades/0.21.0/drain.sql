do $levee$
declare r record;
declare residue text;
declare reached text;
declare belongs text;
declare allowed text[];
begin
  -- Asked only once the function exists: the expression is planned whole, so a missing function would fail it either way.
  if to_regprocedure('public.levee_runtime()') is not null then
    if public.levee_runtime() = 'drain' then
      raise exception 'drain is the app''s runtime role, which reads one scope at a time: a drain reads every scope''s audit'
        using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
    end if;
  end if;
  -- The jobs role is the one the worker policy on Oxbow's own job table (the one Levee's enqueue trigger guards) names: it reaches
  -- the queue and none of the app's tables.
  if exists (select 1 from pg_policy p join pg_trigger t on t.tgrelid = p.polrelid and t.tgname = 'levee_oxbow_enqueue'
             where p.polname = 'levee_oxbow_worker' and 'drain'::regrole = any(p.polroles)) then
    raise exception 'drain is the jobs role, which works the queue and reaches none of the app''s tables: a drain reads every scope''s audit'
      using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
  end if;
  -- The drains' tables from before 0.17.0, which the events module installs and declares now: a role that reaches them
  -- (a drain still working) is granted again only once it has, or it would lose its cursor here; refused before anything
  -- changes. A role that doesn't reach them loses nothing.
  if to_regclass('public.levee_event_cursor') is not null
     and (has_table_privilege('drain', 'public.levee_event_cursor', 'SELECT, INSERT, UPDATE, DELETE')
       or (to_regclass('public.levee_event_rejected') is not null
         and has_table_privilege('drain', 'public.levee_event_rejected', 'SELECT, INSERT, UPDATE, DELETE'))) then
    if to_regclass('public.levee_module_table') is null then
      raise exception 'drain''s grants would leave out the drains'' cursors and rejections in public: Levee''s events module keeps them from 0.17.0, and it isn''t installed there'
            using hint = 'Fix: reference Levee.Events from the project that declares the app''s context, and run LeveeSchema.Modules(LeveeComposition.Modules) as the owner before the drains'' grants, every deploy.';
    end if;
    if not exists (select 1 from public.levee_module_table t where t.role = 'drain' and to_regclass(t.relation) = 'public.levee_event_cursor'::regclass) then
      raise exception 'drain''s grants would leave out the drains'' cursors and rejections in public: Levee''s events module keeps them from 0.17.0, and it isn''t installed there'
            using hint = 'Fix: reference Levee.Events from the project that declares the app''s context, and run LeveeSchema.Modules(LeveeComposition.Modules) as the owner before the drains'' grants, every deploy.';
    end if;
  end if;
  -- What no grant gives and no revoke takes: a role above row-level security, one that makes roles or databases, or
  -- one that streams the whole cluster (pg_basebackup reads every table, past any policy).
  select string_agg(attribute, ', ') into residue from pg_roles x
    cross join lateral unnest(array[case when x.rolsuper then 'superuser' end, case when x.rolbypassrls then 'bypassrls' end,
      case when x.rolcreaterole then 'createrole' end, case when x.rolcreatedb then 'createdb' end,
      case when x.rolreplication then 'replication' end]) attribute
    where x.oid = 'drain'::regrole and attribute is not null;
  if residue is not null then
    raise exception 'drain is %, which no grant gives and no revoke takes back', residue
      using hint = 'Fix: alter role drain nosuperuser nobypassrls nocreaterole nocreatedb noreplication: the drain''s role holds the drain''s grants and nothing else. Then run the drain''s grants again.';
  end if;
  -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
  -- in any ACL: the role belongs to none.
  select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
  where m.member = 'drain'::regrole;
  if belongs is not null then
    raise exception 'drain belongs to %, and holds whatever that holds', belongs
      using hint = 'Fix: revoke each from drain: the drain''s role holds the drain''s grants and nothing else. Then run the drain''s grants again.';
  end if;
  -- What it owns, it may do anything with, granted or not: given to someone else, never revoked.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'drain'::regrole and d.deptype = 'o'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()));
  if residue is not null then
    raise exception 'drain owns %, and an owner does anything with what it owns, granted or not', residue
      using hint = 'Fix: give what it owns to the role that owns the schema, as a superuser or a member of both: reassign owned by drain to <owner>; the drain''s role holds the drain''s grants and nothing else. Then run the drain''s grants again.';
  end if;
  -- Everything granted to it, on every kind of object, as Postgres records it: each revoked, as the one granting runs it.
  for r in select d.classid, d.objid from pg_shdepend d
           where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'drain'::regrole and d.deptype = 'a'
             and d.dbid in (0, (select oid from pg_database where datname = current_database())) loop
    begin
      if r.classid = 'pg_class'::regclass then
        -- A table's columns go with it.
        execute format('revoke all on %s from drain', r.objid::regclass);
      elsif r.classid = 'pg_proc'::regclass then
        execute format('revoke all on routine %s from drain', r.objid::regprocedure);
      elsif r.classid = 'pg_namespace'::regclass then
        execute format('revoke all on schema %I from drain', (select nspname from pg_namespace where oid = r.objid));
      elsif r.classid = 'pg_database'::regclass then
        -- Connecting is the database's to allow, as it does for every role: only what makes things in it goes.
        execute format('revoke create, temporary on database %I from drain', (select datname from pg_database where oid = r.objid));
      elsif r.classid = 'pg_largeobject'::regclass then
        execute format('revoke all on large object %s from drain', r.objid);
      elsif r.classid = 'pg_type'::regclass then
        execute format('revoke all on type %s from drain', r.objid::regtype);
      elsif r.classid = 'pg_language'::regclass then
        execute format('revoke all on language %I from drain', (select lanname from pg_language where oid = r.objid));
      elsif r.classid = 'pg_foreign_data_wrapper'::regclass then
        execute format('revoke all on foreign data wrapper %I from drain', (select fdwname from pg_foreign_data_wrapper where oid = r.objid));
      elsif r.classid = 'pg_foreign_server'::regclass then
        execute format('revoke all on foreign server %I from drain', (select srvname from pg_foreign_server where oid = r.objid));
      elsif r.classid = 'pg_tablespace'::regclass then
        execute format('revoke all on tablespace %I from drain', (select spcname from pg_tablespace where oid = r.objid));
      elsif r.classid = to_regclass('pg_catalog.pg_parameter_acl') then
        execute format('revoke all on parameter %s from drain', (select parname from pg_parameter_acl where oid = r.objid));
      end if;
    exception when insufficient_privilege then null;
    end;
  end loop;
  for r in select distinct o.rolname as grantor, n.nspname, d.defaclobjtype from pg_default_acl d
           join pg_roles o on o.oid = d.defaclrole
           left join pg_namespace n on n.oid = d.defaclnamespace
           cross join lateral aclexplode(d.defaclacl) g
           where g.grantee = 'drain'::regrole and pg_has_role(d.defaclrole, 'member') loop
    execute format('alter default privileges for role %I %s revoke all on %s from drain', r.grantor,
      case when r.nspname is null then '' else format('in schema %I', r.nspname) end,
      case r.defaclobjtype when 'r' then 'tables' when 'S' then 'sequences' when 'f' then 'functions' when 'T' then 'types' else 'schemas' end);
  end loop;
  -- What's left another role granted, which this one can't take back: named, so whoever granted it does. Connecting
  -- to the database, which every role needs, is left.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'drain'::regrole and d.deptype = 'a'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()))
    and not (d.classid = 'pg_database'::regclass and not exists (select 1 from pg_database b cross join lateral aclexplode(b.datacl) x
      where b.oid = d.objid and x.grantee = 'drain'::regrole and x.privilege_type <> 'CONNECT'));
  if residue is not null then
    raise exception 'Levee can''t reset drain to its allow-list: it still holds what another role granted on %', residue
      using hint = 'Fix: as the role that granted each (its owner, or one granted it with grant option), revoke it from drain; or alter default privileges ... revoke ... from drain. Then run the drain''s grants again.';
  end if;
  execute 'grant usage on schema public to drain';
  execute 'grant select on public.levee_audit, public.levee_audit_aggregate to drain';
  if to_regclass('public.levee_module_table') is not null then
    for r in select t.relation, t.privileges from public.levee_module_table t where t.role = 'drain' order by t.relation loop
      if to_regclass(r.relation) is not null then
        execute format('grant %s on %s to drain', array_to_string(r.privileges, ', '), to_regclass(r.relation));
      end if;
    end loop;
  end if;
  if to_regclass('public.levee_module_function') is not null then
    for r in select f.function from public.levee_module_function f where f.role = 'drain' order by f.function loop
      if to_regprocedure(r.function) is not null then
        execute format('grant execute on function %s to drain', to_regprocedure(r.function));
      end if;
    end loop;
  end if;
  execute 'drop policy if exists levee_drain_drain on public.levee_audit';
  execute 'create policy levee_drain_drain on public.levee_audit for select to drain using (true)';
  execute 'drop policy if exists levee_drain_drain on public.levee_audit_aggregate';
  execute 'create policy levee_drain_drain on public.levee_audit_aggregate for select to drain using (true)';
  -- What the role holds in effect, through itself, a role it belongs to, PUBLIC or ownership, against the drain's list:
  -- an allow-list over the ACLs, as the runtime role's is, each module's tables from what it recorded, as they were granted.
  allowed := array[]::text[];
  if to_regclass('public.levee_module_table') is not null then
    select coalesce(array_agg(to_regclass(t.relation)::oid::text || ':' || p), array[]::text[]) into allowed
      from public.levee_module_table t cross join unnest(t.privileges) p
      where t.role = 'drain' and to_regclass(t.relation) is not null;
  end if;
  with held as (
    select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
    union all
    select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
  )
  select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
  join pg_namespace s on s.oid = c.relnamespace
  where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
    and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
    and (pg_has_role('drain', c.relowner, 'member')
      or exists (select 1 from held h
        where h.oid = c.oid and (h.grantee = 0 or pg_has_role('drain', h.grantee, 'member'))
          and not (c.oid in ('public.levee_audit'::regclass, 'public.levee_audit_aggregate'::regclass) and h.privilege_type = 'SELECT')
          and (c.oid::text || ':' || h.privilege_type) <> all (allowed)));
  if reached is not null then
    raise exception 'drain reaches more than the drain''s tables allow: %', reached
      using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run the drain''s grants again.';
  end if;
  select string_agg(what, ', ') into reached from (
    select format('schema %I (create)', n.nspname) as what from pg_namespace n
      where n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%' and has_schema_privilege('drain', n.oid, 'CREATE')
    union all
    select format('database %I (create)', current_database()) where has_database_privilege('drain', current_database(), 'CREATE')
    union all
    select format('large object %s', m.oid) from pg_largeobject_metadata m
      where current_setting('lo_compat_privileges') = 'on' or exists (select 1 from aclexplode(m.lomacl) x where x.grantee = 0)
    union all
    -- A function that runs as its owner, which the role may call through PUBLIC: Levee's own are revoked from PUBLIC, and
    -- granted. One in a schema the role can't use it can't call, so an app's private schema is left.
    select format('function %s (security definer)', p.oid::regprocedure) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
      where p.prosecdef and n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%'
        and has_schema_privilege('drain', n.oid, 'USAGE')
        and not exists (select 1 from pg_depend e where e.classid = 'pg_proc'::regclass and e.objid = p.oid and e.deptype = 'e')
        and (p.proacl is null or exists (select 1 from aclexplode(p.proacl) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
  ) beyond;
  if reached is null and to_regclass('pg_catalog.pg_parameter_acl') is not null then
    execute 'select string_agg(format(''setting %s'', a.parname), '', '') from pg_parameter_acl a cross join lateral aclexplode(a.paracl) x where x.grantee = 0'
      into reached;
  end if;
  if reached is not null then
    raise exception 'drain reaches more than its grants allow, through PUBLIC: %', reached
      using hint = 'Fix: as the owner of each, revoke it from PUBLIC (revoke create on schema public from public; revoke execute on function f() from public; revoke select on large object n from public), and grant what needs it to its role alone. Then run the drain''s grants again.';
  end if;
end $levee$;
