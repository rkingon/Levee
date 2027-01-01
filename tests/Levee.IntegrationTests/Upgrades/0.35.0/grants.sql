do $levee$
declare r record;
declare t regclass;
declare residue text;
declare reached text;
declare belongs text;
begin
  if to_regprocedure('public.levee_keys_exact()') is not null and to_regprocedure('public.levee_policies_read_once()') is null then
    raise exception using message = 'public.levee_policies_read_once() isn''t there, which 0.18.0''s upgrade of Levee''s schema installs, so nothing shows that upgrade ran: where it didn''t (a migration recorded without UpgradeLeveeSchema()), Levee''s policies may still read its calls again for every row and what 0.18.0 adds may be missing, so it''s refused: the Tool''s deploy stops here and the Host doesn''t start. Fix: as the schema''s owner, add a new migration (dotnet ef migrations add LeveeUpgrade) whose Up is migrationBuilder.UpgradeLeveeSchema(), then run the Tool as every deploy does. A migration already applied isn''t run again, so the call goes in a new one, not in an applied one left empty.';
  end if;
  if to_regprocedure('public.levee_keys_exact()') is not null and exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('public.levee_membership') and a.attname = 'role' and not a.attisdropped) then
    raise exception using message = 'public''s Levee schema holds one role a member, as before 0.25.0, whose memberships and invitations hold a set of roles each, so this release reads none of them: the Tool''s deploy stops here and the Host doesn''t start. Fix: as the schema''s owner, add a new migration (dotnet ef migrations add LeveeRoleSets) whose Up is migrationBuilder.UpgradeLeveeSchema(); with every Host and worker of the release before stopped, run the Tool as every deploy does (the migrations, the modules, the grants), then start this release''s. A Host of the release before doesn''t run on the upgraded schema.';
  end if;
  -- What no grant gives and no revoke takes: a role above row-level security, one that makes roles or databases, or
  -- one that streams the whole cluster (pg_basebackup reads every table, past any policy).
  select string_agg(attribute, ', ') into residue from pg_roles x
    cross join lateral unnest(array[case when x.rolsuper then 'superuser' end, case when x.rolbypassrls then 'bypassrls' end,
      case when x.rolcreaterole then 'createrole' end, case when x.rolcreatedb then 'createdb' end,
      case when x.rolreplication then 'replication' end]) attribute
    where x.oid = 'app'::regrole and attribute is not null;
  if residue is not null then
    raise exception 'app is %, which no grant gives and no revoke takes back', residue
      using hint = 'Fix: alter role app nosuperuser nobypassrls nocreaterole nocreatedb noreplication: the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
  -- in any ACL: the role belongs to none.
  select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
  where m.member = 'app'::regrole;
  if belongs is not null then
    raise exception 'app belongs to %, and holds whatever that holds', belongs
      using hint = 'Fix: revoke each from app: the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- What it owns, it may do anything with, granted or not: given to someone else, never revoked.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'o'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()));
  if residue is not null then
    raise exception 'app owns %, and an owner does anything with what it owns, granted or not', residue
      using hint = 'Fix: give what it owns to the role that owns the schema, as a superuser or a member of both: reassign owned by app to <owner>; the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- Everything granted to it, on every kind of object, as Postgres records it: each revoked, as the one granting runs it.
  for r in select d.classid, d.objid from pg_shdepend d
           where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'a'
             and d.dbid in (0, (select oid from pg_database where datname = current_database())) loop
    begin
      if r.classid = 'pg_class'::regclass then
        -- A table's columns go with it.
        execute format('revoke all on %s from app', r.objid::regclass);
      elsif r.classid = 'pg_proc'::regclass then
        execute format('revoke all on routine %s from app', r.objid::regprocedure);
      elsif r.classid = 'pg_namespace'::regclass then
        execute format('revoke all on schema %I from app', (select nspname from pg_namespace where oid = r.objid));
      elsif r.classid = 'pg_database'::regclass then
        -- Connecting is the database's to allow, as it does for every role: only what makes things in it goes.
        execute format('revoke create, temporary on database %I from app', (select datname from pg_database where oid = r.objid));
      elsif r.classid = 'pg_largeobject'::regclass then
        execute format('revoke all on large object %s from app', r.objid);
      elsif r.classid = 'pg_type'::regclass then
        execute format('revoke all on type %s from app', r.objid::regtype);
      elsif r.classid = 'pg_language'::regclass then
        execute format('revoke all on language %I from app', (select lanname from pg_language where oid = r.objid));
      elsif r.classid = 'pg_foreign_data_wrapper'::regclass then
        execute format('revoke all on foreign data wrapper %I from app', (select fdwname from pg_foreign_data_wrapper where oid = r.objid));
      elsif r.classid = 'pg_foreign_server'::regclass then
        execute format('revoke all on foreign server %I from app', (select srvname from pg_foreign_server where oid = r.objid));
      elsif r.classid = 'pg_tablespace'::regclass then
        execute format('revoke all on tablespace %I from app', (select spcname from pg_tablespace where oid = r.objid));
      elsif r.classid = to_regclass('pg_catalog.pg_parameter_acl') then
        execute format('revoke all on parameter %s from app', (select parname from pg_parameter_acl where oid = r.objid));
      end if;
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
  -- What's left another role granted, which this one can't take back: named, so whoever granted it does. Connecting
  -- to the database, which every role needs, is left.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'a'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()))
    and not (d.classid = 'pg_database'::regclass and not exists (select 1 from pg_database b cross join lateral aclexplode(b.datacl) x
      where b.oid = d.objid and x.grantee = 'app'::regrole and x.privilege_type <> 'CONNECT'));
  if residue is not null then
    raise exception 'Levee can''t reset app to its allow-list: it still holds what another role granted on %', residue
      using hint = 'Fix: as the role that granted each (its owner, or one granted it with grant option), revoke it from app; or alter default privileges ... revoke ... from app. Then run Levee''s grants again.';
  end if;
  execute 'grant usage on schema public to app';
  -- Here too, for an installation whose schema an app's migration made once and never upgrades.
  execute 'revoke all on function public.levee_scope(), public.levee_platform() from public';
  if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
             where p.oid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
               and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
    raise exception 'PUBLIC may still run public.levee_scope() or public.levee_platform(), which every policy reads the scope through, so a login granted a table could read every scope''s rows'
      using hint = 'Fix: as the role that granted it, revoke execute on function public.levee_scope(), public.levee_platform() from public; as their owner, run this again.';
  end if;
  execute 'grant execute on function public.levee_scope(), public.levee_platform() to app';
  if to_regprocedure('public.levee_holder()') is not null then
    execute 'grant execute on function public.levee_holder(), public.levee_holders_any() to app';
  end if;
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
  -- An installation from before 0.9.0 counts no quota until the owner upgrades it, and a quota's operation is refused.
  if to_regprocedure('public.levee_quota_take(text, text, text, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take(text, text, text, integer, integer) to app';
  end if;
  -- An installation from before 0.11.0 has no secret to make a vendor's key under until the owner upgrades it, and a keyed
  -- action's Host doesn't start. The table isn't the role's: it reads the secret through the function alone.
  if to_regprocedure('public.levee_vendor_key_secret()') is not null then
    execute 'grant execute on function public.levee_vendor_key_secret() to app';
  end if;
  -- An installation from before 0.29.0 keeps no provider action's answer until the owner upgrades it, and a kept action's
  -- Host doesn't start. The table isn't the role's: it reads and forgets through the functions alone.
  if to_regprocedure('public.levee_kept_tokens(bytea, bytea)') is not null then
    execute 'grant execute on function public.levee_kept_tokens(bytea, bytea), public.levee_kept_forget(bytea, bytea), public.levee_kept_refresh(bytea, bytea, uuid, uuid) to app';
  end if;
  -- An installation from before 0.10.0 counts no member's value until the owner upgrades it, and such a quota's operation is refused.
  if to_regprocedure('public.levee_quota_take_value(text, text, bytea, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take_value(text, text, bytea, integer, integer) to app';
  end if;
  -- An installation from before 0.12.0 counts nothing across a parent or the platform until the owner upgrades it, and
  -- such a quota's Host doesn't start.
  if to_regprocedure('public.levee_quota_take_across(text, text, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take_across(text, text, integer, integer) to app';
  end if;
  -- An installation from before alpha.5.1 records no billed send until the owner upgrades it, and refuses one. Its
  -- record is read by the role and written only through the writers: its policies are its own, not an app table's.
  if to_regclass('public.levee_billed_send') is not null then
    execute 'grant select on public.levee_billed_send to app';
  end if;
  -- A held call's records, read as its rows are (0.17.0): its holder's alone, or every holder's to an operation reaching them.
  if to_regprocedure('public.levee_holder()') is not null then
    for t in select c.oid::regclass from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
             where n.nspname = 'public' and c.relname in ('levee_audit', 'levee_audit_aggregate', 'levee_audit_part', 'levee_billed_send', 'levee_once', 'levee_usage')
               and exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = c.oid and a.attname = 'every_holder' and not a.attisdropped) loop
      execute format('drop policy if exists levee_holder_reads on %s', t);
      execute format('create policy levee_holder_reads on %s as restrictive for select to app using ((select public.levee_holders_any()) '
        || 'or (not every_holder and coalesce(holder, %L) in (%L, (select public.levee_holder()))))', t, '', '');
    end loop;
  end if;
  -- An installation from before 0.10.0 names no billed send's endpoint origin until the owner upgrades it.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) to app';
  end if;
  -- 0.9.x's writer, which forwards to this release's: granted where it's there, so an instance of 0.9.x still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  -- alpha.6.1's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6.1 still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  -- An installation from before 0.23.0 records no usage until the owner upgrades it, and a Host declaring a recorded meter
  -- doesn't start. Read as the billed sends are, after the holder's reads above, and written only through its writer.
  if to_regclass('public.levee_usage') is not null then
    execute 'grant select on public.levee_usage to app';
    execute 'grant execute on function public.levee_usage_record(uuid, text, text, text, text, text, text, text, numeric) to app';
  end if;
  -- An installation from before 0.9.0 keeps no once marker until the owner upgrades it. Read as the billed sends are,
  -- and written only through its writers.
  if to_regclass('public.levee_once') is not null then
    execute 'grant select on public.levee_once to app';
    execute 'grant execute on function public.levee_once_claim(text, text, text, text, text, interval, regclass, bigint), public.levee_once_hand(uuid, uuid, interval, interval), public.levee_once_reclaim(uuid, bigint, interval, regclass, bigint), public.levee_once_end(uuid, uuid, text), public.levee_once_settle(uuid, boolean) to app';
  end if;
  -- An installation from before 0.11.0 keeps no connection's OAuth grant until the owner upgrades it. Neither table is the
  -- role's: it reaches a grant through the writers alone.
  if to_regprocedure('public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval)') is not null then
    execute 'grant execute on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval), public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea), public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea), public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) to app';
  end if;
  -- An installation from before 0.17.0 keeps no consent's attempt until the owner upgrades it.
  if to_regprocedure('public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz)') is not null then
    execute 'grant execute on function public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz), public.levee_oauth_attempt_read(text, text, bytea, text), public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea) to app';
  end if;
  -- An installation from before 0.21.0 stages no consent and begins none for a holder until the owner upgrades it.
  if to_regprocedure('public.levee_oauth_consent_stage(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea, interval)') is not null then
    execute 'grant execute on function public.levee_oauth_consent_stage(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea, interval), public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_consent_reject(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_grant_generation(text, text, text, text, uuid, uuid), public.levee_oauth_staged_read(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_staged_hand(text, text, text, text, uuid, uuid, bigint), public.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz, boolean, text, text), public.levee_oauth_attempt_read(text, text, bytea, text, boolean, text, text), public.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea, boolean, text, text, boolean) to app';
  end if;
  -- An installation from before 0.22.0 confirms no consent as continuing another until the owner upgrades it.
  if to_regprocedure('public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint)') is not null then
    execute 'grant execute on function public.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint) to app';
  end if;
  -- An installation from before alpha.6.1 keeps no read until the owner upgrades it.
  if to_regprocedure('public.levee_read_generations()') is not null then
    execute 'grant execute on function public.levee_read_generations() to app';
  end if;
  -- An installation from before alpha.6.3 has no parents until the owner upgrades it.
  if to_regprocedure('public.levee_parent()') is not null then
    execute 'grant execute on function public.levee_parent(), public.levee_scope_parent_pin(), '
      || 'public.levee_scope_parents_declared(), public.levee_scope_parents_problems() to app';
  end if;
  -- An installation from before alpha.6.6 holds no caller to a parent until the owner upgrades it.
  if to_regprocedure('public.levee_scope_parent_hold(text)') is not null then
    execute 'grant execute on function public.levee_scope_parent_hold(text), public.levee_scope_parent_pin_level(text), '
      || 'public.levee_partition_claim(text, text), public.levee_partition_route(text) to app';
  end if;
  -- An installation from before alpha.6.6 records no job's end until the owner upgrades it.
  if to_regprocedure('public.levee_job_end_succeed(regclass, bigint, timestamptz)') is not null then
    execute 'grant execute on function public.levee_job_end_hold(regclass, bigint, timestamptz), public.levee_job_end_succeed(regclass, bigint, timestamptz), public.levee_job_end_reached(regclass, bigint, timestamptz), public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text), public.levee_job_end_find(regclass, bigint), public.levee_job_end_take(regclass, bigint), public.levee_job_end_delivered(regclass, bigint), public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer), public.levee_job_end_stranded(regclass), public.levee_job_end_sweep(regclass), public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) to app';
  end if;
  -- An installation from before 0.9.0 marks no job whose run reached a vendor unbilled until the owner upgrades it.
  if to_regprocedure('public.levee_job_end_reach(regclass, bigint, timestamptz)') is not null then
    execute 'grant execute on function public.levee_job_end_reach(regclass, bigint, timestamptz) to app';
  end if;
  -- An installation from before 0.8.0 holds no memberships until the owner upgrades it (and one from before 0.25.0 is
  -- refused above, or at the start before 0.15.0).
  if to_regprocedure('public.levee_membership_grant(text, text[], uuid[], text)') is not null then
    execute 'grant execute on function public.levee_membership_list(), public.levee_membership_mine(), public.levee_membership_grant(text, text[], uuid[], text), public.levee_membership_revoke(text, text) to app';
  end if;
  -- An installation from before 0.8.0 founds no partition until the owner upgrades it; an invitation's acceptance is
  -- Levee.Invitations', granted below with its module's functions.
  if to_regprocedure('public.levee_membership_found(text)') is not null then
    execute 'grant execute on function public.levee_membership_found(text) to app';
  end if;
  -- An installation from before 0.10.0 holds no membership at a parent until the owner upgrades it (and one from before
  -- 0.25.0 is refused above, or at the start before 0.15.0).
  if to_regprocedure('public.levee_parent_membership_grant(text, text[], uuid[], text)') is not null then
    execute 'grant execute on function public.levee_membership_pin_inherited(), public.levee_parent_membership_pin(text), public.levee_parent_membership_list(), public.levee_parent_membership_grant(text, text[], uuid[], text), public.levee_parent_membership_revoke(text, text), public.levee_parent_membership_mine(), public.levee_parent_membership_found(text, text, text) to app';
  end if;
  -- An installation from before 0.33.0 lists no partition a parent's membership reaches until the owner upgrades it: the
  -- consent page offers a member's own partitions alone meanwhile.
  if to_regprocedure('public.levee_membership_reach(text[], boolean, text, text, integer)') is not null then
    execute 'grant execute on function public.levee_membership_reach(text[], boolean, text, text, integer) to app';
  end if;
  -- An installation from before 0.25.0 holds no tenant's roles (and is refused above).
  if to_regprocedure('public.levee_tenant_role_list()') is not null then
    execute 'grant execute on function public.levee_tenant_role_list(), public.levee_tenant_role_resolve(uuid[], boolean), public.levee_tenant_role_define(uuid, text, text[]), public.levee_tenant_role_edit(uuid, text, text[]), public.levee_tenant_role_delete(uuid), public.levee_tenant_role_admin_list(text), public.levee_tenant_role_admin_resolve(text, uuid[]) to app';
  end if;
  -- An installation from before 0.12.0 lets the platform administer no parent's membership until the owner upgrades it.
  if to_regprocedure('public.levee_parent_membership_admin_grant(text, text, text[], uuid[], text)') is not null then
    execute 'grant execute on function public.levee_parent_membership_admin_list(text), public.levee_parent_membership_admin_grant(text, text, text[], uuid[], text), public.levee_parent_membership_admin_revoke(text, text, text) to app';
  end if;
  -- An installation from before 0.18.0 lists no parents until the owner upgrades it.
  if to_regprocedure('public.levee_parent_directory_keys(text, integer)') is not null then
    execute 'grant execute on function public.levee_parent_directory_keys(text, integer), public.levee_parent_directory(text[], text) to app';
  end if;
  -- An installation from before 0.20.0 ends no parent until the owner upgrades it.
  if to_regprocedure('public.levee_parent_end(text, text)') is not null then
    execute 'grant execute on function public.levee_parent_end(text, text) to app';
  end if;
  -- An installation from before 0.8.0 keeps no API keys, and one from before 0.15.0 none by its lead, until the owner upgrades it.
  if to_regprocedure('public.levee_api_key_resolve(text, text)') is not null then
    execute 'grant execute on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text), public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz), public.levee_api_key_revoke(uuid), public.levee_api_key_list(), public.levee_api_key_caller(text, text), public.levee_api_key_resolve(text, text), public.levee_api_key_touch(uuid) to app';
  end if;
  -- An installation from before 0.10.0 registers no clients until the owner upgrades it.
  if to_regprocedure('public.levee_registered_client_resolve(text)') is not null then
    execute 'grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[]), public.levee_registered_client_revoke(uuid), public.levee_registered_client_list(), public.levee_registered_client_resolve(text), public.levee_registered_client_live(uuid), public.levee_registered_client_activate(text) to app';
  end if;
  -- An installation from before 0.17.0 records no modules until the owner upgrades it; then each module's functions,
  -- as its install recorded them, since the reset above took them back.
  if to_regprocedure('public.levee_module_version(text)') is not null then
    execute 'grant execute on function public.levee_module_version(text) to app';
  end if;
  if to_regclass('public.levee_module_function') is not null then
    for r in select f.function from public.levee_module_function f where f.role = 'runtime' order by f.function loop
      if to_regprocedure(r.function) is not null then
        execute format('grant execute on function %s to app', to_regprocedure(r.function));
      end if;
    end loop;
  end if;
  -- Record search, where a migration installed it: the search and what a Host's start asks of it, never its tables.
  if to_regprocedure('public.levee_search(regclass, text, integer, text)') is not null then
    execute 'grant execute on function public.levee_search(regclass, text, integer, text), public.levee_search_problems(text[], text[]) to app';
  end if;
  -- An installation from before 0.15.0 lists no credential leads until the owner upgrades it.
  if to_regprocedure('public.levee_credential_leads()') is not null and to_regprocedure('public.levee_credential_leads_unlisted()') is not null then
    execute 'grant execute on function public.levee_credential_leads(), public.levee_credential_leads_unlisted() to app';
  end if;
  -- An installation from before 0.12.0 hands over no client, and registers none at a parent, until the owner upgrades it.
  if to_regprocedure('public.levee_registered_client_take(text)') is not null then
    execute 'grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[], boolean), public.levee_registered_client_hand_over(uuid), public.levee_registered_client_listed(), public.levee_registered_client_find(text), public.levee_registered_client_take(text) to app';
  end if;
  -- alpha.6's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6 still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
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
           where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write', 'levee_parent_read', 'levee_parent_write', 'levee_parent_member_write', 'levee_platform_only', 'levee_partition_read', 'levee_partition_write')
             and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure) loop
    execute format('grant usage on schema %I to app', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = t));
    execute format(case when t in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part'),
                                  to_regclass('public.levee_billed_send'), to_regclass('public.levee_once'), to_regclass('public.levee_usage')) then 'grant select on %s to app'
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
    where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write', 'levee_parent_read', 'levee_parent_write', 'levee_parent_member_write', 'levee_platform_only', 'levee_partition_read', 'levee_partition_write')
      and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
  )
  select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
  join pg_namespace s on s.oid = c.relnamespace
  where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
    -- An extension's own relations (PostGIS's spatial_ref_sys, granted to PUBLIC) are the extension's, not the app's.
    and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
    and (pg_has_role('app', c.relowner, 'member')
      or exists (select 1 from held h
        where h.oid = c.oid and (h.grantee = 0 or pg_has_role('app', h.grantee, 'member'))
          and h.privilege_type <> all (case
            -- Its audit, its billed sends, its once markers and its usage: read, and added to through Levee's writers alone.
            when c.oid in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part'),
              to_regclass('public.levee_billed_send'), to_regclass('public.levee_once'), to_regclass('public.levee_usage')) then array['SELECT']
            -- Its own tables: what row-level security holds (truncate, say, empties every scope's rows).
            when c.oid in (select oid from ours) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
            -- Their sequences: what an insert draws from.
            when c.relkind = 'S' and exists (select 1 from pg_depend q where q.classid = 'pg_class'::regclass and q.objid = c.oid
              and q.deptype in ('a', 'i') and q.refobjid in (select oid from ours)) then array['USAGE', 'SELECT']
            -- Another's: nothing.
            else array[]::text[] end)));
  if reached is not null then
    raise exception 'app reaches more than this installation''s tables allow: %', reached
      using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run Levee''s grants again.';
  end if;
  execute $levee_then$do $levee_roles$
begin
  if not exists (select 1 from pg_catalog.pg_roles where rolname = 'app' and rolcanlogin) then
    raise exception 'The app''s role app isn''t a login role here'
      using hint = 'Fix: create role app login, a role of its own that owns nothing, then run the grants again.';
  end if;
  if not exists (select 1 from pg_catalog.pg_roles where rolname = 'jobs' and rolcanlogin) then
    raise exception 'The jobs role jobs isn''t a login role here'
      using hint = 'Fix: create role jobs login, a role of its own apart from the app''s, then run the grants again.';
  end if;
end $levee_roles$;
-- Levee's calls of Oxbow's functions, refused before any is made where the queue can't answer them.
do $levee_oxbow$
declare
  v_prefix text := 'oxbow_';
  v_installed int;
  v_unreachable text;
begin
v_installed := 0;
if to_regclass('public.' || v_prefix || 'migration') is null and to_regclass('public.' || v_prefix || 'job') is not null then
  raise exception using message = format('Oxbow''s queue public.%1$sjob is there, but public.%1$smigration, where Oxbow records its schema version, isn''t, so no migration can tell what it''s to apply. Fix: as the owner, restore public.%1$smigration with a row for each version the queue''s tables are at, then apply Oxbow''s migrations past it and the grants again.', v_prefix);
end if;
if to_regclass('public.' || v_prefix || 'migration') is not null then
  execute format('select coalesce(max(version), 0) from public.%I', v_prefix || 'migration') into v_installed;
end if;
if v_installed < 4 then
  raise exception using message = format('Oxbow''s queue public.%1$sjob is at schema version %2$s, and Levee''s functions call what version 4 installs (%1$sjob_insert, %1$sjob_cancel, %1$sjob_retry), so a job couldn''t be enqueued, cancelled or retried.', v_prefix, v_installed),
    hint = case when v_prefix = 'oxbow_' then 'Fix: as the owner, before the grants, what dotnet levee db schema --jobs prints (LeveeJobsSchema.Create()), which applies Oxbow''s migrations past the version installed; where the app''s own migrations install Oxbow''s tables, in a new migration of the app''s: migrationBuilder.Sql(LeveeJobsSchema.Create()).' else format('Fix: as the owner, once, before the grants, the SQL of OxbowSchema.GetMigrations(%2$s, 4, "public", "%1$s").', v_prefix, v_installed) end;
end if;
select string_agg(f.name || ' (' || o.rolname || ')', ', ' order by f.name, o.rolname) into v_unreachable
  from unnest(array['public.' || v_prefix || 'job_insert(text, jsonb, integer, text, integer, timestamptz, text[], jsonb, text)', 'public.' || v_prefix || 'job_cancel(bigint)', 'public.' || v_prefix || 'job_retry(bigint)']) f(name)
  cross join (select current_user::name as rolname union select r.rolname from pg_catalog.pg_proc p join pg_catalog.pg_roles r on r.oid = p.proowner where p.oid = any (array[to_regprocedure('public.levee_oxbow_cancel_job(bigint)'), to_regprocedure('public.levee_oxbow_admin_retry(bigint, timestamptz)'), to_regprocedure('public.levee_oxbow_admin_cancel(bigint, timestamptz)')]::oid[])) o
  where to_regprocedure(f.name) is null or not has_function_privilege(o.rolname, to_regprocedure(f.name), 'execute');
if v_unreachable is not null then
  raise exception using message = format('Oxbow''s queue public.%1$sjob records schema version %2$s, but Levee''s functions can''t call %3$s. Fix: as the owner, grant execute on each function to the role named beside it; one dropped since is made again, in one transaction, by its create function statement and its revoke from public, both from Oxbow''s version 4 script (OxbowSchema.GetMigrations(3, 4, "public", "%1$s")), then that grant.', v_prefix, v_installed, v_unreachable);
end if;
end $levee_oxbow$;
-- Whether the caller this transaction's unit of work runs as is the one a job names, where it may act: a job enqueued
-- in a scope that caller may run in (any, for a platform operation); a process's write in its own scope, whatever the
-- writing transaction's own flag (any scope only for a process the platform started).
create or replace function public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) returns boolean
  language sql stable set search_path = pg_catalog, public as $$
  select caller ->> 0 = current_setting('levee.subject', true)
    and caller -> 1 = to_jsonb(coalesce(current_setting('levee.system', true), '') = 'on')
    and case
      when holding and kind in ('levee_process', 'levee_process_sealed') then
        (caller -> 2 = 'null' and caller -> 3 = 'false')
          or (coalesce(caller ->> 2, '') = public.levee_scope() and caller -> 3 = to_jsonb(public.levee_scope() = ''))
      -- An operation's job holds its attempt as its run's own unit of work, where its caller may act, as it enqueued it.
      when holding then kind in ('levee_operation', 'levee_operation_sealed', 'levee_operation_parent')
        and (public.levee_platform() or caller -> 2 = 'null'
          or caller ->> 2 in (public.levee_scope(), current_setting('levee.caller_scope', true)))
      when kind in ('levee_process', 'levee_process_sealed') then public.levee_platform()
        or (coalesce(caller ->> 2, '') = public.levee_scope() and caller -> 3 = to_jsonb(public.levee_scope() = ''))
      else public.levee_platform() or caller -> 2 = 'null'
        or caller ->> 2 in (public.levee_scope(), current_setting('levee.caller_scope', true))
      end
  $$;
revoke all on function public.levee_oxbow_runs_as(text, jsonb, boolean) from public;

-- What the app's role may enqueue, whole: a row of its own transaction's, waiting to run in no batch, sequence or
-- partition (what Oxbow shares across tenants is its own to set), one of Levee's kinds stamped with the caller this
-- transaction runs as. An envelope Postgres can read names the same caller; a sealed one is held to it by the worker.
drop policy if exists levee_oxbow_enqueue on public.oxbow_job;
drop policy if exists levee_oxbow_enqueued on public.oxbow_job;
drop policy if exists levee_oxbow_enqueued_again on public.oxbow_job;
drop function if exists public.levee_oxbow_enqueues(text, jsonb, jsonb);
-- The holder a job's stamp names (0.17.0), none where it names none: a process's the one its transaction holds, as its
-- scope is its transaction's (any for one the platform started, as any scope is); an operation's job its enqueuer's, as
-- its caller's scope is. An envelope Postgres can read names the same.
create or replace function public.levee_oxbow_holds(kind text, args jsonb, metadata jsonb) returns boolean
  language sql stable set search_path = pg_catalog, public as $$
  select (case
      when kind in ('levee_process', 'levee_process_sealed') then
        (coalesce(jsonb_typeof(metadata -> 'levee:by' -> 'scope'), 'null') = 'null' and coalesce(metadata -> 'levee:by' ->> 'unscoped', 'false') = 'false')
        or coalesce(metadata -> 'levee:by' ->> 'holder', '') = coalesce(current_setting('levee.holder', true), '')
      else coalesce(metadata -> 'levee:by' ->> 'holder', '') = coalesce(current_setting('levee.caller_holder', true), '')
      end)
    and (kind not in ('levee_operation', 'levee_process', 'levee_operation_parent')
      or coalesce(public.levee_oxbow_field(args, 'holder') #>> '{}', '') = coalesce(metadata -> 'levee:by' ->> 'holder', ''))
  $$;
revoke all on function public.levee_oxbow_holds(text, jsonb, jsonb) from public;

create or replace function public.levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text,
  sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) returns boolean
  language sql stable set search_path = pg_catalog, public as $$
  select enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
    and sequence_key is null and sequence_continue_on is null and partition_key is null
    and metadata ? 'levee:by'
    and public.levee_oxbow_runs_as(kind, public.levee_oxbow_caller(kind, args, metadata), holding => false)
    and public.levee_oxbow_holds(kind, args, metadata)
    -- Under a member's consent at a parent, its own kind alone, naming that parent in its stamp and its envelope; any other
    -- transaction, never that kind.
    and coalesce(metadata -> 'levee:by' ->> 'parent', '') = coalesce(current_setting('levee.caller_parent', true), '')
    and (kind = 'levee_operation_parent') = (coalesce(current_setting('levee.caller_parent', true), '') <> '')
    and case
      when kind in ('levee_operation', 'levee_process') then public.levee_oxbow_caller(kind, args, '{}') = public.levee_oxbow_caller(kind, args, metadata)
      when kind = 'levee_operation_parent' then jsonb_typeof(args) = 'object'
        and jsonb_build_array(public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
          coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
          = public.levee_oxbow_caller(kind, args, metadata)
        and coalesce(metadata -> 'levee:by' ->> 'parent', '') <> ''
        and public.levee_oxbow_field(args, 'parent') #>> '{}' = metadata -> 'levee:by' ->> 'parent'
        and coalesce(public.levee_oxbow_field(args, 'client') #>> '{}', '') <> ''
        and public.levee_oxbow_field(args, 'access') is not null
      else kind in ('levee_operation_sealed', 'levee_process_sealed')
      end
  $$;
revoke all on function public.levee_oxbow_admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb) from public;

grant usage on schema public to app;
grant select on public.oxbow_job to app;
-- The columns Oxbow's insert names, no others: an id, an attempt, an outcome are the queue's own.
grant insert (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state, tags, unique_key, unique_states, batch_id, sequence_key, sequence_continue_on, partition_key) on public.oxbow_job to app;
-- Oxbow's ON CONFLICT names the duplicate by updating it to itself; only one this transaction inserted is reached.
grant update (kind) on public.oxbow_job to app;
grant usage on sequence public.oxbow_job_id_seq to app;
-- Oxbow reads its schema's version as it starts, in a process that only enqueues too.
grant select on public.oxbow_migration to app;
grant execute on function public.oxbow_job_state_in_bitmask(bit(8), public.oxbow_job_state) to app;
grant execute on function public.levee_oxbow_admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb),
  public.levee_oxbow_runs_as(text, jsonb, boolean), public.levee_oxbow_holds(text, jsonb, jsonb), public.levee_oxbow_caller(text, jsonb, jsonb),
  public.levee_oxbow_field(jsonb, text) to app;
grant execute on function public.levee_oxbow_hold_attempt(bigint, timestamptz) to app;

-- A job of Levee's cancelled by the write that runs, committed with it: Oxbow's own cancel, in the write's transaction, so
-- its notification and its mark land only if that write commits. Held to the jobs of the write's scope as each was
-- authorized (the platform's reach any), and to their holder; one of no one's or the platform's, or authorized where its row doesn't say,
-- is the platform's to cancel. Another scope's job is looked at, never locked, and answered as none.
create or replace function public.levee_oxbow_cancel_job(job bigint) returns text
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    found_job record;
    target text;
  begin
    select j.kind, j.args, j.metadata into found_job from public.oxbow_job j
      where j.id = job and j.kind in ('levee_operation', 'levee_operation_sealed', 'levee_operation_parent', 'levee_process', 'levee_process_sealed');
    if not found then
      return null;
    end if;
    -- As recorded; for a job queued before it was, a process's scope (where it runs, as its stamp names it), or an
    -- operation's discard's, which keeps the scope it was authorized in.
    target := case
      when found_job.metadata ? 'levee:target' then
        case when jsonb_typeof(found_job.metadata -> 'levee:target') = 'string' then found_job.metadata ->> 'levee:target' end
      when found_job.kind in ('levee_process', 'levee_process_sealed') then
        public.levee_oxbow_caller(found_job.kind, found_job.args, found_job.metadata) ->> 2
      when found_job.kind = 'levee_operation' then
        public.levee_oxbow_field(public.levee_oxbow_field(found_job.args, 'ending'), 'target') #>> '{}'
      end;
    if not coalesce(public.levee_platform() or (target <> '' and target = public.levee_scope()), false) then
      return null;
    end if;
    -- And to the holder it was authorized holding, none for a row from before holders were kept: a sibling's job is no job to it.
    if coalesce(current_setting('levee.holders', true), '') <> 'any'
       and (coalesce(found_job.metadata ->> 'levee:holder', '') <> coalesce(current_setting('levee.holder', true), '')
            or found_job.metadata ->> 'levee:holders' = 'any') then
      return null;
    end if;
    -- Oxbow's cancel waits, as its completer does, for a write the run has open (it holds the row) and for a fetch claiming it.
    return case public.oxbow_job_cancel(job) when 'waiting' then 'waiting' when 'running' then 'running' end;
  end $$;
revoke all on function public.levee_oxbow_cancel_job(bigint) from public;
grant execute on function public.levee_oxbow_cancel_job(bigint) to app;
create or replace function public.levee_oxbow_admin_guard() returns void
  language plpgsql stable set search_path = pg_catalog, public as $$
  begin
    if coalesce(current_setting('levee.admin', true), '') <> 'levee' or not coalesce(public.levee_platform(), false) then
      raise exception 'Oxbow''s queue is administered by Levee''s staff operations alone' using errcode = '42501';
    end if;
  end $$;
revoke all on function public.levee_oxbow_admin_guard() from public;

-- An attempt's error as staff may see it, before anything leaves the owner's functions: the forms Oxbow and Levee write
-- whole (its end, Levee's code and trace), anything else cut to its exception's type, never what it said.
create or replace function public.levee_oxbow_admin_error(e jsonb) returns jsonb
  language plpgsql immutable strict set search_path = pg_catalog as $$
  declare
    said text := e ->> 'error';
    told text[] := regexp_match(said, '^(JobCancelException|JobRetryException|OperationUnavailableException): ([a-z0-9_.]+)( \(trace [0-9a-f]{32}\))?$');
  begin
    if jsonb_typeof(e) is distinct from 'object' then
      return null;
    end if;
    return jsonb_build_object('attempt', e -> 'attempt', 'at', e -> 'at', 'error', case
      when said in ('Stuck job rescued by Oxbow''s rescuer.', 'JobCancelledException: Job was cancelled remotely.') then said
      when starts_with(said, 'TimeoutException: Job timed out after ') then 'TimeoutException: Job timed out after '
      -- One of Levee's own ends, believed only with a code of Levee's: Oxbow's exceptions are public, and any code may say anything.
      when told is not null and told[2] = any (array['internal', 'unauthenticated', 'operation.unknown', 'input.invalid', 'operation.streams', 'operation.answers_once', 'scope.missing', 'scope.undeclared', 'operation.cancelled', 'scope.caller', 'not_implemented', 'scope.parent', 'scope.member', 'scope.guest', 'scope.holder', 'scope.role', 'scope.last_owner', 'role.unknown', 'role.taken', 'role.held', 'role.at_parent', 'scope.taken', 'scope.parent_held', 'scope.uninvited', 'invitation.another_address', 'access.not_granted', 'staff.connection_queued', 'access.beyond_issuer', 'access.unknown', 'access.unassignable', 'access.reserved', 'credential.receipt_unavailable', 'effects.undeclared', 'scope.violation', 'conflict', 'store.constraint', 'store.contention', 'store.unavailable', 'caller.unconfirmed', 'stream.view_changed', 'stream.credential_expired', 'store.stale', 'store.invalid_value', 'platform.unreachable', 'provider.unavailable', 'provider.rate_limited', 'provider.unexpected_response', 'provider.credential_refused', 'provider.credential_unreadable', 'provider.credential_unavailable', 'provider.consent_required', 'provider.consent_superseded', 'provider.consent_discontinued', 'provider.consent_unknown', 'provider.endpoint_refused', 'provider.destination_refused', 'provider.request_too_large', 'webhooks.event_unknown', 'job.deadline_passed', 'effect.in_flight', 'effect.may_have_acted', 'inbound.undecided', 'inbound.unreadable', 'inbound.binding_changed', 'inbound.handed_elsewhere', 'inbound.filter_busy', 'inbound.attempts_spent', 'idempotency.invalid_key', 'idempotency.mismatch', 'idempotency.replayed', 'antiforgery.invalid', 'live.caller_changed', 'guest.too_many', 'guest.refused', 'guest.unavailable', 'guest.key_missing', 'sign_in.address_invalid', 'sign_in.elsewhere', 'sign_in.uninvited', 'sign_in.code_wrong', 'sign_in.code_expired', 'sign_in.too_many', 'sign_in.verification_invalid', 'sign_in.refused', 'sign_in.signed_in', 'sign_in.session_changed', 'sign_in.guest_moved', 'sign_in.guest_refused', 'sign_in.unavailable', 'session.unavailable', 'device.denied', 'device.expired', 'quota.exceeded', 'flag.off', 'access.staff_only', 'approval.required']) then said
      when said ~ '^[A-Za-z_][A-Za-z0-9_.`]*: ' then substring(said from '^([A-Za-z_][A-Za-z0-9_.`]*): ') || ': '
    end);
  end $$;
revoke all on function public.levee_oxbow_admin_error(jsonb) from public;

-- What staff see of a job: who and where, never its arguments; each attempt's error read down to what Levee wrote there.
create or replace function public.levee_oxbow_admin_view(j public.oxbow_job, p_errors boolean) returns jsonb
  language plpgsql stable set search_path = pg_catalog, public as $$
  declare
    caller jsonb := public.levee_oxbow_caller(j.kind, j.args, j.metadata);
    ended text;
  begin
    execute format('select state from %I.levee_job_end where job_table = $1 and job_id = $2', 'public')
      into ended using 'public.oxbow_job'::regclass, j.id;
    return jsonb_build_object('id', j.id, 'kind', j.kind, 'queue', j.queue, 'state', j.state::text, 'attempt', j.attempt,
      'max_attempts', j.max_attempts, 'created_at', j.created_at, 'scheduled_at', j.scheduled_at, 'attempted_at', j.attempted_at,
      'finalized_at', j.finalized_at,
      'name', coalesce(j.metadata ->> 'levee:operation', case
        when j.kind = 'levee_operation' then public.levee_oxbow_field(j.args, 'operation') #>> '{}'
        when j.kind = 'levee_process' then public.levee_oxbow_field(j.args, 'process') #>> '{}' end),
      'targeted', j.metadata ? 'levee:target', 'target', j.metadata -> 'levee:target',
      'by_subject', caller ->> 0, 'by_system', caller -> 1,
      'cancel_requested', j.metadata ? 'cancel_attempted_at', 'ended', ended,
      'errors', case when p_errors then coalesce((select jsonb_agg(public.levee_oxbow_admin_error(e) order by n)
          from unnest(j.errors) with ordinality u(e, n)), '[]')
        else coalesce(public.levee_oxbow_admin_error(j.errors[array_upper(j.errors, 1)]), 'null') end);
  end $$;
revoke all on function public.levee_oxbow_admin_view(public.oxbow_job, boolean) from public;

-- Newest first, a page at a time below p_before.
create or replace function public.levee_oxbow_admin_jobs(p_states text[], p_queue text, p_target text, p_before bigint, p_take integer)
  returns setof jsonb
  language plpgsql stable security definer set search_path = pg_catalog, public as $$
  begin
    perform public.levee_oxbow_admin_guard();
    return query select public.levee_oxbow_admin_view(j, false) from public.oxbow_job j
      where (p_states is null or j.state::text = any (p_states)) and (p_queue is null or j.queue = p_queue)
        and (p_target is null or j.metadata ->> 'levee:target' = p_target) and (p_before is null or j.id < p_before)
      order by j.id desc
      limit least(greatest(p_take, 0), 100);
  end $$;
revoke all on function public.levee_oxbow_admin_jobs(text[], text, text, bigint, integer) from public;

create or replace function public.levee_oxbow_admin_job(p_job bigint) returns jsonb
  language plpgsql stable security definer set search_path = pg_catalog, public as $$
  begin
    perform public.levee_oxbow_admin_guard();
    return (select public.levee_oxbow_admin_view(j, true) from public.oxbow_job j where j.id = p_job);
  end $$;
revoke all on function public.levee_oxbow_admin_job(bigint) from public;

-- Run again what didn't finish, by Oxbow's own retry, its row otherwise whole: who enqueued it, where it was
-- authorized, its attempts and their errors. Only the execution staff saw (its attempted_at, none for a job never
-- fetched), under the row's lock a fetch skips, then the job's end lock the abandonment's end decision waits on. Never one that ran to its end,
-- one whose end Levee decided (a success committed before Oxbow knew, a discard) or decides (one declaring a discard Oxbow
-- ended), nor one whose discard a run would only decide again.
create or replace function public.levee_oxbow_admin_retry(p_job bigint, p_attempted timestamptz) returns text
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    j public.oxbow_job;
    ended text;
    attempts integer;
  begin
    perform public.levee_oxbow_admin_guard();
    select * into j from public.oxbow_job where id = p_job and kind in ('levee_operation', 'levee_operation_sealed', 'levee_operation_parent', 'levee_process', 'levee_process_sealed') for update;
    if not found then
      return 'not_found';
    end if;
    if j.attempted_at is distinct from p_attempted then
      return 'moved';
    end if;
    -- After the row, as an end Oxbow decided takes it alone (LeveeSchema.JobEndLock): whichever is first, the other sees it.
    perform pg_advisory_xact_lock(1818588776, hashtext(('public.oxbow_job'::regclass)::oid::text || '/' || p_job));
    if j.state = 'running' then
      return 'running';
    end if;
    if j.state = 'completed' then
      return 'completed';
    end if;
    if j.state in ('available', 'scheduled', 'pending') then
      return 'waiting';
    end if;
    execute format('select state from %I.levee_job_end where job_table = $1 and job_id = $2', 'public')
      into ended using 'public.oxbow_job'::regclass, j.id;
    if ended is not null then
      return 'ended';
    end if;
    attempts := coalesce((j.metadata ->> 'levee:attempts')::integer,
      (public.levee_oxbow_field(public.levee_oxbow_field(j.args, 'ending'), 'attempts') #>> '{}')::integer);
    -- A job whose discard Levee decides, once Oxbow ended it: that end is its hook's to record, whenever it's told, and a run
    -- again would leave that word to end a later execution.
    -- So is a sealed one queued before 0.18.0, whose envelope can't say whether it declares one.
    if j.state in ('cancelled', 'discarded')
       and (attempts is not null or (right(j.kind, 7) = '_sealed' and not j.metadata ? 'levee:operation')) then
      return 'ended';
    end if;
    if attempts is not null and j.attempt >= attempts then
      return 'spent';
    end if;
    -- Oxbow's retry answers 'spent' at its smallint ceiling, and 'duplicate' where another live job holds its unique key.
    return coalesce(public.oxbow_job_retry(p_job), 'not_found');
  end $$;
revoke all on function public.levee_oxbow_admin_retry(bigint, timestamptz) from public;

-- Levee's cancel, at any scope and holder: the execution staff saw alone, its notification and mark landing only if
-- the staff's write commits.
create or replace function public.levee_oxbow_admin_cancel(p_job bigint, p_attempted timestamptz) returns text
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    j public.oxbow_job;
  begin
    perform public.levee_oxbow_admin_guard();
    select * into j from public.oxbow_job where id = p_job and kind in ('levee_operation', 'levee_operation_sealed', 'levee_operation_parent', 'levee_process', 'levee_process_sealed') for no key update;
    if not found then
      return 'not_found';
    end if;
    if j.attempted_at is distinct from p_attempted then
      return 'moved';
    end if;
    return coalesce(public.oxbow_job_cancel(p_job), 'not_found');
  end $$;
revoke all on function public.levee_oxbow_admin_cancel(bigint, timestamptz) from public;
grant execute on function public.levee_oxbow_admin_jobs(text[], text, text, bigint, integer), public.levee_oxbow_admin_job(bigint),
  public.levee_oxbow_admin_retry(bigint, timestamptz), public.levee_oxbow_admin_cancel(bigint, timestamptz) to app;
create policy levee_oxbow_enqueue on public.oxbow_job for insert to app
  with check (public.levee_oxbow_admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
    kind, args, metadata));
create policy levee_oxbow_enqueued on public.oxbow_job for select to app using (levee_enqueued_in = pg_current_xact_id());
create policy levee_oxbow_enqueued_again on public.oxbow_job for update to app using (levee_enqueued_in = pg_current_xact_id())
  with check (public.levee_oxbow_admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
    kind, args, metadata));
GRANT USAGE ON SCHEMA public TO "jobs";
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_job, public.oxbow_queue, public.oxbow_leader TO "jobs";
GRANT SELECT ON public.oxbow_migration TO "jobs";
GRANT USAGE ON SEQUENCE public.oxbow_job_id_seq TO "jobs";
GRANT EXECUTE ON FUNCTION public.oxbow_job_state_in_bitmask(bit(8), public.oxbow_job_state) TO "jobs";
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_batch TO "jobs";
GRANT USAGE ON SEQUENCE public.oxbow_batch_id_seq TO "jobs";

-- durable periodic jobs
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_periodic_job TO "jobs";

-- rate limiting
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_rate_limit TO "jobs";
-- job steps
GRANT SELECT, INSERT ON public.oxbow_job_step TO "jobs";

-- Only the owner migrates, whatever a release of Oxbow grants on its migration table.
revoke insert, update, delete on public.oxbow_migration from jobs;
drop policy if exists levee_oxbow_worker on public.oxbow_job;
create policy levee_oxbow_worker on public.oxbow_job to jobs using (true) with check (true);$levee_then$;
  -- After the package's grants, which can give the role a schema it couldn't use before (Oxbow's, public).
  select string_agg(what, ', ') into reached from (
    select format('schema %I (create)', n.nspname) as what from pg_namespace n
      where n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%' and has_schema_privilege('app', n.oid, 'CREATE')
    union all
    select format('database %I (create)', current_database()) where has_database_privilege('app', current_database(), 'CREATE')
    union all
    select format('large object %s', m.oid) from pg_largeobject_metadata m
      where current_setting('lo_compat_privileges') = 'on' or exists (select 1 from aclexplode(m.lomacl) x where x.grantee = 0)
    union all
    -- A function that runs as its owner, which the role may call through PUBLIC: Levee's own are revoked from PUBLIC, and
    -- granted. One in a schema the role can't use it can't call, so an app's private schema is left.
    select format('function %s (security definer)', p.oid::regprocedure) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
      where p.prosecdef and n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%'
        and has_schema_privilege('app', n.oid, 'USAGE')
        and not exists (select 1 from pg_depend e where e.classid = 'pg_proc'::regclass and e.objid = p.oid and e.deptype = 'e')
        and (p.proacl is null or exists (select 1 from aclexplode(p.proacl) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
  ) beyond;
  if reached is null and to_regclass('pg_catalog.pg_parameter_acl') is not null then
    execute 'select string_agg(format(''setting %s'', a.parname), '', '') from pg_parameter_acl a cross join lateral aclexplode(a.paracl) x where x.grantee = 0'
      into reached;
  end if;
  if reached is not null then
    raise exception 'app reaches more than its grants allow, through PUBLIC: %', reached
      using hint = 'Fix: as the owner of each, revoke it from PUBLIC (revoke create on schema public from public; revoke execute on function f() from public; revoke select on large object n from public), and grant what needs it to its role alone. Then run Levee''s grants again.';
  end if;
end $levee$;
